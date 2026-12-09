using System.Diagnostics;
using System.Text;
using System.Threading;
using static PowerForge.DotNetPublishPipelineRunner;

namespace PowerForge;

/// <summary>
/// Runs the child processes of a publish run: dotnet commands in the run's safe child environment, signing tools,
/// and plain tool processes with optional timeouts, cancellation and redirected output capture.
/// </summary>
internal sealed partial class DotNetPublishProcessExecutor
{
    private readonly ILogger _logger;
    private readonly IProcessRunner _processRunner;
    private readonly AsyncLocal<CancellationToken> _cancellationToken;

    /// <param name="logger">Logger for dotnet command warnings and verbose output.</param>
    /// <param name="processRunner">Runs dotnet and signing tool processes.</param>
    /// <param name="cancellationToken">The runner's ambient cancellation token; its current value is read on each call.</param>
    internal DotNetPublishProcessExecutor(
        ILogger logger,
        IProcessRunner processRunner,
        AsyncLocal<CancellationToken> cancellationToken)
    {
        _logger = logger;
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _cancellationToken = cancellationToken;
    }

    internal void RunDotnet(
        string workingDir,
        IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string?>? environmentVariables = null)
    {
        var result = RunCancellableProcess("dotnet", workingDir, args, environmentVariables);
        if (result.ExitCode != 0)
        {
            var stderr = (result.StdErr ?? string.Empty).TrimEnd();
            var stdout = (result.StdOut ?? string.Empty).TrimEnd();

            var stderrTail = TailLines(stderr, maxLines: 80, maxChars: 8000);
            var stdoutTail = TailLines(stdout, maxLines: 80, maxChars: 8000);

            var msg = ExtractBestFailureLine(!string.IsNullOrWhiteSpace(stderrTail) ? stderrTail : stdoutTail);
            if (string.IsNullOrWhiteSpace(msg)) msg = "dotnet failed.";

            throw new DotNetPublishCommandException(
                message: msg,
                fileName: DotNetToolchainScope.ActiveDotNetExecutablePath ?? "dotnet",
                workingDirectory: string.IsNullOrWhiteSpace(workingDir) ? Environment.CurrentDirectory : workingDir,
                args: args,
                exitCode: result.ExitCode,
                stdOut: stdout,
                stdErr: stderr);
        }

        DotNetRepositoryReleaseService.LogWarningLines(_logger, $"dotnet {FirstArgument(args)}", result.StdOut, result.StdErr);
        if (_logger.IsVerbose)
        {
            if (!string.IsNullOrWhiteSpace(result.StdOut)) _logger.Verbose(result.StdOut.TrimEnd());
            if (!string.IsNullOrWhiteSpace(result.StdErr)) _logger.Verbose(result.StdErr.TrimEnd());
        }
    }

    internal (int ExitCode, string StdOut, string StdErr) RunCancellableProcess(
        string fileName,
        string workingDir,
        IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string?>? environmentVariables,
        bool useDotNetEnvironment = true)
    {
        fileName = ResolveDotNetChildExecutable(fileName, workingDir);
        IEnumerable<string> inheritedVariableNames = Environment.GetEnvironmentVariables().Keys
            .Cast<object?>()
            .Select(key => key?.ToString())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!);
        IReadOnlyDictionary<string, string?> safeEnvironment = useDotNetEnvironment
            ? CreateSafeDotNetChildEnvironment(
                environmentVariables,
                inheritedVariableNames,
                removeUnapprovedAmbient: DotNetToolchainScope.ActiveStrictDotNetEnvironment,
                resolvedDotNetExecutablePath: fileName)
            : CreateSafeMsBuildChildEnvironment(
                environmentVariables,
                inheritedVariableNames,
                removeUnapprovedAmbient: DotNetToolchainScope.ActiveStrictDotNetEnvironment);
        var lineReceived = DotNetToolchainScope.ActiveProcessLineReceived;
        var result = _processRunner.RunAsync(
                new ProcessRunRequest(
                    fileName,
                    string.IsNullOrWhiteSpace(workingDir) ? Environment.CurrentDirectory : workingDir,
                    args,
                    Timeout.InfiniteTimeSpan,
                    safeEnvironment,
                    captureOutput: true,
                    captureError: true,
                    outputLineReceived: lineReceived,
                    errorLineReceived: lineReceived),
                _cancellationToken.Value)
            .GetAwaiter()
            .GetResult();
        ValidateActiveDotNetInstallationSnapshot(fileName, verifyHashes: false);
        DotNetToolchainScope.ActiveNativeAotPathSnapshot?.ValidateUnchanged(verifyHashes: false);
        _cancellationToken.Value.ThrowIfCancellationRequested();
        return (result.ExitCode, result.StdOut, result.StdErr);
    }

    internal ProcessRunResult RunSigningTool(
        string signToolPath,
        string workingDirectory,
        IReadOnlyList<string> arguments,
        TimeSpan timeout)
    {
        var result = _processRunner.RunAsync(
                new ProcessRunRequest(
                    signToolPath,
                    workingDirectory,
                    arguments,
                    timeout),
                _cancellationToken.Value)
            .GetAwaiter()
            .GetResult();
        _cancellationToken.Value.ThrowIfCancellationRequested();
        return result;
    }

    internal static (int ExitCode, string StdOut, string StdErr) RunProcess(
        string fileName,
        string workingDir,
        IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string?>? environmentVariables = null)
    {
        var result = RunProcessCore(fileName, workingDir, args, timeout: null, environmentVariables);
        return (result.ExitCode, result.StdOut, result.StdErr);
    }

    private static (int ExitCode, string StdOut, string StdErr, bool TimedOut) RunProcessWithTimeout(
        string fileName,
        string workingDir,
        IReadOnlyList<string> args,
        TimeSpan timeout,
        CancellationToken cancellationToken)
        => RunProcessCore(
            fileName,
            workingDir,
            args,
            timeout,
            environmentVariables: null,
            cancellationToken);

    internal static (int ExitCode, string StdOut, string StdErr, bool TimedOut) RunProcessCore(
        string fileName,
        string workingDir,
        IReadOnlyList<string> args,
        TimeSpan? timeout,
        IReadOnlyDictionary<string, string?>? environmentVariables,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        fileName = ResolveGitChildExecutable(fileName);
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDir) ? Environment.CurrentDirectory : workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        ProcessStartInfoEncoding.TryApplyUtf8(psi);

        DotNetProcessLifetime.DisableBuildServerReuse(psi);
        if (environmentVariables is not null)
        {
            foreach (var variable in environmentVariables)
            {
                if (string.IsNullOrWhiteSpace(variable.Key))
                    continue;

                if (variable.Value is null)
                    psi.EnvironmentVariables.Remove(variable.Key);
                else
                    psi.EnvironmentVariables[variable.Key] = variable.Value;
            }
        }

#if NET472
        psi.Arguments = BuildWindowsArgumentString(args);
#else
        foreach (var a in args) psi.ArgumentList.Add(a);
#endif

        using var p = Process.Start(psi)!;
        using var cancellationRegistration = cancellationToken.Register(
            static state => TryKillProcessTree((Process)state!),
            p);
        if (timeout.HasValue && timeout.Value > TimeSpan.Zero && timeout.Value != Timeout.InfiniteTimeSpan)
        {
            var stdoutCapture = new RedirectedProcessOutput();
            var stderrCapture = new RedirectedProcessOutput();
            var exited = false;
            var completed = false;
            try
            {
                stdoutCapture = RedirectedProcessOutput.Start(p.StandardOutput);
                stderrCapture = RedirectedProcessOutput.Start(p.StandardError);
                exited = p.WaitForExit(ToTimeoutMilliseconds(timeout.Value));
                if (!exited) TryKillProcessTree(p);
                // A short-lived parent can exit while an inherited pipe remains open in a
                // descendant. Give an already-armed reader enough time to drain the parent's
                // final chunk under loaded CI hosts before cancelling the inherited handle.
                DrainRedirectedOutputReads(stdoutCapture, stderrCapture, TimeSpan.FromSeconds(1));
                completed = true;
            }
            finally
            {
                if (!completed) TryKillProcessTree(p);
                try { StopRedirectedOutputReads(stdoutCapture, stderrCapture); }
                catch when (!completed) { /* Preserve the original failure after both readers finish. */ }
            }
            string timedStdout = stdoutCapture.Snapshot();
            string timedStderr = stderrCapture.Snapshot();
            if (!exited)
                timedStderr = AppendProcessTimeoutMessage(timedStderr, timeout.Value);
            cancellationToken.ThrowIfCancellationRequested();
            return exited
                ? (p.ExitCode, timedStdout, timedStderr, false)
                : (-1, timedStdout, timedStderr, true);
        }

        Task<string> stdoutReadTask = p.StandardOutput.ReadToEndAsync();
        Task<string> stderrReadTask = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        Task.WaitAll(stdoutReadTask, stderrReadTask);
        cancellationToken.ThrowIfCancellationRequested();
        return (p.ExitCode, stdoutReadTask.Result, stderrReadTask.Result, false);
    }

    private static string AppendProcessTimeoutMessage(string stderr, TimeSpan timeout)
    {
        string timeoutMessage = $"Process timed out after {Math.Ceiling(timeout.TotalSeconds)} second(s).";
        return string.IsNullOrEmpty(stderr)
            ? timeoutMessage
            : stderr.TrimEnd() + Environment.NewLine + timeoutMessage;
    }

    private static int ToTimeoutMilliseconds(TimeSpan timeout)
    {
        var milliseconds = timeout.TotalMilliseconds;
        if (milliseconds >= int.MaxValue) return int.MaxValue;
        return Math.Max(1, (int)Math.Ceiling(milliseconds));
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
#if NET472
            process.Kill();
#else
            process.Kill(entireProcessTree: true);
#endif
        }
        catch
        {
            // best effort
        }
        try
        {
            process.WaitForExit(5000);
        }
        catch
        {
            // best effort
        }
    }

#if NET472
    internal static string BuildWindowsArgumentString(IEnumerable<string> arguments)
        => string.Join(" ", arguments.Select(EscapeWindowsArgument));

    // Based on .NET's internal ProcessStartInfo quoting behavior for Windows CreateProcess.
    private static string EscapeWindowsArgument(string arg)
    {
        if (arg is null) return "\"\"";
        if (arg.Length == 0) return "\"\"";

        bool needsQuotes = arg.Any(ch => char.IsWhiteSpace(ch) || ch == '"');
        if (!needsQuotes) return arg;

        var sb = new StringBuilder();
        sb.Append('"');

        int backslashCount = 0;
        foreach (var ch in arg)
        {
            if (ch == '\\')
            {
                backslashCount++;
                continue;
            }

            if (ch == '"')
            {
                sb.Append('\\', backslashCount * 2 + 1);
                sb.Append('"');
                backslashCount = 0;
                continue;
            }

            if (backslashCount > 0)
            {
                sb.Append('\\', backslashCount);
                backslashCount = 0;
            }

            sb.Append(ch);
        }

        if (backslashCount > 0)
            sb.Append('\\', backslashCount * 2);

        sb.Append('"');
        return sb.ToString();
    }
#endif

    internal static string? TailLines(string? text, int maxLines, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var normalized = (text ?? string.Empty).Replace("\r\n", "\n");
        var end = normalized.Length;
        if (end == 0) return null;

        maxLines = Math.Max(1, maxLines);
        maxChars = Math.Max(1, maxChars);

        int lines = 0;
        int start = 0;
        for (int i = end - 1; i >= 0; i--)
        {
            if (normalized[i] == '\n')
            {
                lines++;
                if (lines > maxLines)
                {
                    start = i + 1;
                    break;
                }
            }
        }

        var tail = normalized.Substring(start).TrimEnd();
        if (tail.Length > maxChars)
            tail = tail.Substring(tail.Length - maxChars);
        return tail;
    }

    private static string FirstArgument(IReadOnlyList<string> args)
        => args.Count > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0] : "command";
}
