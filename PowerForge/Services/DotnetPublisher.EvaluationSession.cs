using System.Diagnostics;
using System.Text;

namespace PowerForge;

public sealed partial class DotnetPublisher
{
    // Keep SDK assemblies out of the calling PowerShell process. The worker lives for
    // one pre-restore snapshot only. Small, standalone projects pay no startup cost.
    internal sealed class EvaluationSession : IDisposable
    {
        private readonly DotnetPublisher _owner;
        private readonly string _directory;
        private readonly string _configuration;
        private readonly string _artifacts;
        private readonly string? _sdk;
        private readonly string _temp = Path.Combine(Path.GetTempPath(), "pf-" + Guid.NewGuid().ToString("N"));
        private Process? _process;
        private bool _disabled;
        internal int WorkerReads { get; private set; }

        internal EvaluationSession(DotnetPublisher owner, string root, string configuration, string artifacts)
        {
            _owner = owner;
            _directory = Path.GetDirectoryName(Path.GetFullPath(root))!;
            _configuration = configuration;
            _artifacts = artifacts;
            _sdk = FindFile(_directory, "global.json");
        }

        private static string? FindFile(string directory, string name)
        {
            for (var current = new DirectoryInfo(directory); current != null; current = current.Parent)
            {
                var file = Path.Combine(current.FullName, name);
                if (File.Exists(file)) return file;
            }
            return null;
        }

        internal ProjectBuildContext Read(string path, string? framework)
        {
            var directory = Path.GetDirectoryName(path)!;
            if (!_disabled && (_process != null || framework == null) &&
                FindFile(directory, "global.json") == _sdk && FindFile(directory, "Directory.Build.rsp") == null)
            {
                try
                {
                    var result = TryRead(path, framework);
                    if (result != null) return result;
                }
                catch (Exception ex) { Disable(ex); }
            }
            return _owner.ReadProjectBuildContext(path, _configuration, framework, _artifacts);
        }

        private ProjectBuildContext? TryRead(string path, string? framework)
        {
            if (_process == null) Start();
            var worker = _process!;
            var fields = new[] { path, _configuration, _artifacts, framework ?? "" };
            worker.StandardInput.WriteLine(string.Join(" ", fields.Select(value =>
                Convert.ToBase64String(Encoding.UTF8.GetBytes(value)))));
            var response = worker.StandardOutput.ReadLineAsync();
            if (!response.Wait(TimeSpan.FromMinutes(2)))
                throw new TimeoutException("Timed out waiting for project evaluation.");
            var line = response.GetAwaiter().GetResult();
            const string prefix = "PFGRAPH ";
            if (line == "PFSCALAR")
                return null;
            if (line == null || !line.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected SDK worker response.");
            var result = ParseProjectBuildContext(path, Encoding.UTF8.GetString(
                Convert.FromBase64String(line.Substring(prefix.Length))));
            WorkerReads++;
            return result;
        }

        private void Start()
        {
#if NET472
            Directory.CreateDirectory(_temp);
#else
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(_temp);
            else Directory.CreateDirectory(_temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
#endif
            foreach (var name in new[] { "ReadGraph.cs", "ReadGraph.proj" })
            {
                using var source = typeof(DotnetPublisher).Assembly.GetManifestResourceStream("PowerForge." + name)!;
                using var file = File.Open(Path.Combine(_temp, name), FileMode.CreateNew);
                source.CopyTo(file);
            }

            var info = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = _directory,
                Arguments = $"msbuild \"{Path.Combine(_temp, "ReadGraph.proj")}\" -nologo -v:q -m:1 -nr:false -noAutoResponse",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            ProcessStartInfoEncoding.TryApplyUtf8(info);
            DotNetProcessLifetime.DisableBuildServerReuse(info);
            _process = Process.Start(info)!;
            _process.BeginErrorReadLine();
        }

        private void Disable(Exception ex)
        {
            _disabled = true;
            _owner._logger.Verbose($"Using individual MSBuild evaluations. {ex.Message}");
            Dispose();
        }

        public void Dispose()
        {
            using var process = _process;
            _process = null;
            if (process != null)
            {
                try { process.StandardInput.Close(); } catch (IOException) { }
                if (!process.WaitForExit(5000))
                {
                    try { process.Kill(); } catch (InvalidOperationException) { }
                    process.WaitForExit(5000);
                }
            }

            try { if (Directory.Exists(_temp)) Directory.Delete(_temp, true); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _owner._logger.Warn($"Could not clean up evaluation directory '{_temp}': {ex.Message}");
            }
        }
    }
}
