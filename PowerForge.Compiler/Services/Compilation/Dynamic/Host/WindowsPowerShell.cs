using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;

/// <summary>Starts the Windows PowerShell 5.1 that is part of Windows. The executable only carries the script and its modules.</summary>
public static partial class HostedScript
{
    private static string Root = "";

    private static string Program => typeof(HostedScript).Assembly.Location;

    [STAThread]
    private static int Main(string[] args)
#if WINDOWLESS
        => Windowless.Run(() => Start(args));
#else
        => Start(args);
#endif

    private static int Start(string[] args)
    {
        try { Root = Extract(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine(error.Message); return 1; }
        // PowerShell 7 passes its own module folders on, whose modules don't load here. It removes them when it starts powershell.exe.
        var places = (Environment.GetEnvironmentVariable("PSModulePath") ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(static place => place.IndexOf(@"\PowerShell\Modules", StringComparison.OrdinalIgnoreCase) < 0 && place.IndexOf(@"\PowerShell\7", StringComparison.OrdinalIgnoreCase) < 0);
        var start = Arguments(args, Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules"), new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), @"WindowsPowerShell\Modules") }, places);
        // What powershell.exe itself calls. The reference assemblies are older than PowerShell 5.1 and don't have it.
        var entry = Assembly.Load("Microsoft.PowerShell.ConsoleHost, Version=3.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35").GetType("Microsoft.PowerShell.UnmanagedPSEntry", throwOnError: true)!;
        return (int)entry.GetMethod("Start", new[] { typeof(string), typeof(string[]) })!.Invoke(Activator.CreateInstance(entry), new object?[] { null, start })!;
    }

    /// <summary>Extracts the script files and modules once for each build, and replaces files that were cleaned up since.</summary>
    private static string Extract()
    {
        var assembly = typeof(HostedScript).Assembly;
        using var user = WindowsIdentity.GetCurrent();
        var elevated = new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
        // A program with administrator rights must not run files that the same user's other programs can change.
        var chosen = Environment.GetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR");
        if (string.IsNullOrEmpty(chosen)) chosen = elevated ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp") : Path.GetTempPath();
        var root = Path.Combine(Directory.CreateDirectory(chosen).FullName, Name + "-" + Resource("Payload.id") + (elevated ? "-admin" : ""));
        Protect(root, user.User!, elevated);
        using var archive = new ZipArchive(assembly.GetManifestResourceStream("Payload.zip")!, ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            var file = new FileInfo(Path.Combine(root, entry.FullName));
            if (entry.Name.Length == 0 || file.Exists && file.Length == entry.Length) continue;
            file.Directory!.Create();
            // Another copy of the program can be extracting too.
            var part = file.FullName + "." + Guid.NewGuid().ToString("N");
            entry.ExtractToFile(part);
            try { if (file.Exists) File.Replace(part, file.FullName, null); else File.Move(part, file.FullName); }
            catch (IOException) when (File.Exists(file.FullName)) { File.Delete(part); }
        }
        return root;
    }

    /// <summary>
    /// Creates the folder so that nobody else can put files in it. Services and elevated programs can share a temporary folder
    /// with other users, and what is extracted here gets run.
    /// </summary>
    private static void Protect(string folder, SecurityIdentifier user, bool elevated)
    {
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var trusted = new[] { elevated ? administrators : user, administrators, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) };
        if (!Directory.Exists(folder))
        {
            var access = new DirectorySecurity();
            access.SetAccessRuleProtection(true, false);
            foreach (var who in trusted) access.AddAccessRule(new FileSystemAccessRule(who, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            if (elevated) access.SetOwner(administrators);
            Directory.CreateDirectory(folder, access);
        }
        // This also covers a folder that someone created first.
        var security = Directory.GetAccessControl(folder, AccessControlSections.Owner | AccessControlSections.Access);
        var others = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Any(rule => rule.AccessControlType == AccessControlType.Allow && !trusted.Contains(rule.IdentityReference));
        if (others || !trusted.Contains(security.GetOwner(typeof(SecurityIdentifier)))) throw new UnauthorizedAccessException("Other users can change the folder that the program is extracted to: " + folder);
    }
}
