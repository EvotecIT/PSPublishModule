using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

/// <summary>Runs the packaged script with PowerShell's own console host. The other part of this class starts it.</summary>
public static partial class HostedScript
{
    private static string Name => typeof(HostedScript).Assembly.GetName().Name!;

    private static string Extracted(string name) => Path.GetFullPath(Path.Combine(Root, name));

    private static string Resource(string name)
    {
        using var reader = new StreamReader(typeof(HostedScript).Assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }

    /// <summary>Prepares the environment, and returns the arguments that make PowerShell run the script.</summary>
    /// <param name="own">PowerShell's own modules.</param>
    /// <param name="installed">Where PowerShell looks for installed modules. It would put a folder that is missing here first.</param>
    /// <param name="further">Other places that are already set.</param>
    private static string[] Arguments(string[] args, string own, string[] installed, IEnumerable<string> further)
    {
        // Packaged modules come before the machine's, so that another version isn't used instead. PowerShell's own come first of
        // all: otherwise finding a command such as Join-Path reads every module installed on the machine at each start.
        Environment.SetEnvironmentVariable("PSModulePath", string.Join(Path.PathSeparator.ToString(), new[] { own, Extracted("ScriptModules") }.Concat(installed).Concat(further).Where(static place => place.Length > 0).Distinct()));
        // The scripts are extracted, but see the places they had around the original script as theirs, starting from the executable.
        var files = Resource("Files.txt").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var main = "";
        for (var number = 0; number < files.Length; number++)
        {
            var file = Extracted($"ScriptFiles/{number}/{Path.GetFileName(files[number])}");
            var place = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Program)!, files[number]));
            if (number == 0) main = file;
            Environment.SetEnvironmentVariable("HostedFile" + number, file);
            Environment.SetEnvironmentVariable("HostedPath" + number, place);
            Environment.SetEnvironmentVariable("HostedFolder" + number, Path.GetDirectoryName(place));
        }
        // Included files are read from the package, unless there is another version beside the program.
        var data = Resource("Data.txt").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
        for (var number = 0; number < data.Length; number++)
        {
            // Each line has the name in the package and the place it had, seen from the script.
            var (packed, place) = (data[number].Substring(0, data[number].IndexOf('/')), data[number].Substring(data[number].IndexOf('/') + 1));
            var beside = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Program)!, place));
            // The folder of the program itself, or one above it, is always there and says nothing about another version.
            var replaced = place is not ("." or "..") && !place.StartsWith("../", StringComparison.Ordinal) && (File.Exists(beside) || Directory.Exists(beside));
            Environment.SetEnvironmentVariable("HostedData" + number, replaced ? beside : Extracted($"ScriptData/{number}/{packed}"));
        }
        // A package holds files only.
        foreach (var folder in Resource("Folders.txt").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries)) Directory.CreateDirectory(Extracted("ScriptData/" + folder));
        var start = new[] { "-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", main }.Concat(args);
#if WINDOWLESS
        // Nobody could answer a question in a console that isn't shown.
        start = new[] { "-NonInteractive" }.Concat(start);
#endif
        return start.ToArray();
    }
}
