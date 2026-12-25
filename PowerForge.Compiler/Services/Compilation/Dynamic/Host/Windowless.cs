#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Gives a program without a console window a console that is never shown. PowerShell can't run without one, and the programs
/// that a script starts would each open their own. Because nobody sees that console, a failure is shown in a message box.
/// </summary>
internal static class Windowless
{
    private const int Input = -10, Output = -11, Error = -12;

    internal static int Run(Func<int> script)
    {
        // What the program was started with stays: its output can go to a file or to another program.
        var (noInput, noOutput, noError) = (IsMissing(Input), IsMissing(Output), IsMissing(Error));
        Attach();
        if (noInput) SetStdHandle(Input, Open("NUL"));
        if (noOutput) SetStdHandle(Output, Open("CONOUT$"));
        if (!noError) return script();
        if (!Environment.UserInteractive) { SetStdHandle(Error, Open("CONOUT$")); return script(); }

        using var pipe = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        SetStdHandle(Error, pipe.ClientSafePipeHandle.DangerousGetHandle());
        // The code page of the console doesn't have every letter.
        Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true });
        var errors = new MemoryStream();
        var reading = Task.Run(() =>
        {
            var buffer = new byte[4096];
            for (int count; (count = pipe.Read(buffer, 0, buffer.Length)) > 0;)
                // The message box shows the beginning only. The rest is read so that whoever writes it can go on.
                lock (errors) if (errors.Length < 65536) errors.Write(buffer, 0, count);
        });
        var code = script();
        if (code == 0) return 0;
        pipe.DisposeLocalCopyOfClientHandle();
        // A program that the script left running can keep the other end open.
        reading.Wait(500);
        string text;
        lock (errors) text = Regex.Replace(Encoding.UTF8.GetString(errors.ToArray()), "\u001b\\[[0-9;]*m", "").Trim();
        if (text.Length > 0) MessageBoxW(IntPtr.Zero, text.Length > 2000 ? text.Substring(0, 2000) + "..." : text, Path.GetFileNameWithoutExtension(Environment.GetCommandLineArgs()[0]), 0x10);
        return code;
    }

    /// <summary>Only a program that has a console window by nature can get a hidden one, so this starts one and shares its console.</summary>
    private static void Attach()
    {
        using var owner = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c set /p line=") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true })!;
        // The console exists a moment after the program does.
        for (var tries = 0; tries < 200 && !AttachConsole(owner.Id) && !owner.HasExited; tries++) Thread.Sleep(10);
        // The console stays for as long as anything uses it.
        owner.StandardInput.BaseStream.Dispose();
    }

    private static bool IsMissing(int which) => GetFileType(GetStdHandle(which)) == 0;

    private static IntPtr Open(string name)
    {
        // Programs that the script starts use it too.
        var inherited = new Security { Length = Marshal.SizeOf<Security>(), Inherit = 1 };
        return CreateFileW(name, 0xC0000000, 3, ref inherited, 3, 0, IntPtr.Zero);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Security
    {
        internal int Length;
        internal IntPtr Descriptor;
        internal int Inherit;
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int process);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int which);

    [DllImport("kernel32.dll")]
    private static extern bool SetStdHandle(int which, IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern int GetFileType(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(string name, uint access, int share, ref Security security, int mode, int flags, IntPtr template);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr owner, string text, string title, uint type);
}
