using System.Text;

namespace PowerForge.Tests;

[Collection("DocumentationPowerShellHost")]
public sealed class DocumentationCollectorBuiltinIsolationTests
{
    public static IEnumerable<object[]> HostExecutables()
    {
        var hosts = OperatingSystem.IsWindows() ? new[] { "pwsh.exe", "powershell.exe" } : new[] { "pwsh" };
        foreach (var host in hosts)
        foreach (var exportedName in new[] { "Get-Command", "Where-Object", "Sort-Object", "GetDocumentedModuleCommands" })
            yield return new object[] { host, exportedName };
    }

    [Theory]
    [MemberData(nameof(HostExecutables))]
    public void CollectorCommandDiscovery_IsolatesBuiltinCmdletsFromTargetModuleExports(string host, string exportedName)
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-doc-builtin-isolation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string moduleName = "BuiltinIsolationFixture";
            var exportedNames = new[] { exportedName };
            File.WriteAllText(
                Path.Combine(root, moduleName + ".psm1"),
                string.Join(Environment.NewLine, exportedNames.Select(name =>
                    $"function {name} {{ }}")) +
                Environment.NewLine + "Export-ModuleMember -Function " + string.Join(", ", exportedNames),
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(root, moduleName + ".psd1"),
                "@{" + Environment.NewLine +
                "RootModule = 'BuiltinIsolationFixture.psm1'" + Environment.NewLine +
                "ModuleVersion = '1.0.0'" + Environment.NewLine +
                "GUID = '50505050-5050-5050-5050-505050505050'" + Environment.NewLine +
                "FunctionsToExport = @(" + string.Join(", ", exportedNames.Select(name => $"'{name}'")) + ")" + Environment.NewLine +
                "CmdletsToExport = @()" + Environment.NewLine +
                "AliasesToExport = @()" + Environment.NewLine +
                "VariablesToExport = @()" + Environment.NewLine +
                "}",
                new UTF8Encoding(false));

            var scriptPath = Path.Combine(root, "ValidateBuiltinIsolation.ps1");
            var outputPath = Path.Combine(root, "commands.txt");
            File.WriteAllText(
                scriptPath,
                "param([string]$ManifestPath, [string]$OutputPath)" + Environment.NewLine +
                StopOnError + Environment.NewLine +
                EmbeddedScripts.Load("Scripts/Documentation/Export-HelpJson.Protocol.ps1") +
                Environment.NewLine + "try {" + Environment.NewLine +
                "$getDocumentedModuleCommands = (Microsoft.PowerShell.Core\\Get-Command GetDocumentedModuleCommands -CommandType Function).ScriptBlock" + Environment.NewLine +
                "$module = Microsoft.PowerShell.Core\\Import-Module -Name $ManifestPath -Force -PassThru -Function '*' -Cmdlet '*' -Alias '__none__' -Variable '__none__'" + Environment.NewLine +
                "$names = @(& $getDocumentedModuleCommands $module | Microsoft.PowerShell.Core\\ForEach-Object { [string]$_.Name })" + Environment.NewLine +
                "[System.IO.File]::WriteAllLines($OutputPath, $names, [System.Text.UTF8Encoding]::new($false))" + Environment.NewLine +
                "} finally { if ($module) { Microsoft.PowerShell.Core\\Remove-Module $module -Force -ErrorAction SilentlyContinue } }",
                new UTF8Encoding(false));

            var run = new ExecutablePowerShellRunner(host, root).Run(
                new PowerShellRunRequest(
                    scriptPath,
                    new[] { Path.Combine(root, moduleName + ".psd1"), outputPath },
                    TimeSpan.FromSeconds(20)));
            AssertScriptSucceeded(run);
            Assert.Equal(exportedNames, File.ReadAllLines(outputPath));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    public static IEnumerable<object[]> PowerShellHosts()
    {
        var hosts = OperatingSystem.IsWindows() ? new[] { "pwsh.exe", "powershell.exe" } : new[] { "pwsh" };
        foreach (var host in hosts)
            yield return new object[] { host };
    }

    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public void CollectorParameterDiscovery_HandlesParameterNamedKeys(string host)
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-doc-parameter-keys-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string moduleName = "ParameterKeysFixture";
            File.WriteAllText(
                Path.Combine(root, moduleName + ".psm1"),
                "function Get-ParameterKeysFixture { [CmdletBinding()] param([string]$Keys) }" + Environment.NewLine +
                "Export-ModuleMember -Function Get-ParameterKeysFixture",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(root, moduleName + ".psd1"),
                "@{" + Environment.NewLine +
                "RootModule = 'ParameterKeysFixture.psm1'" + Environment.NewLine +
                "ModuleVersion = '1.0.0'" + Environment.NewLine +
                "GUID = '60606060-6060-6060-6060-606060606060'" + Environment.NewLine +
                "FunctionsToExport = @('Get-ParameterKeysFixture')" + Environment.NewLine +
                "CmdletsToExport = @()" + Environment.NewLine +
                "AliasesToExport = @()" + Environment.NewLine +
                "VariablesToExport = @()" + Environment.NewLine +
                "}",
                new UTF8Encoding(false));

            var scriptPath = Path.Combine(root, "ValidateParameterKeys.ps1");
            var outputPath = Path.Combine(root, "parameters.txt");
            File.WriteAllText(
                scriptPath,
                "param([string]$ManifestPath, [string]$OutputPath)" + Environment.NewLine +
                StopOnError + Environment.NewLine +
                EmbeddedScripts.Load("Scripts/Documentation/Export-HelpJson.Protocol.ps1") +
                Environment.NewLine + "try {" + Environment.NewLine +
                "$getParameterNames = (Microsoft.PowerShell.Core\\Get-Command GetDocumentationParameterNames -CommandType Function).ScriptBlock" + Environment.NewLine +
                "$module = Microsoft.PowerShell.Core\\Import-Module -Name $ManifestPath -Force -PassThru -Function '*' -Cmdlet '*' -Alias '__none__' -Variable '__none__'" + Environment.NewLine +
                "$command = Microsoft.PowerShell.Core\\Get-Command Get-ParameterKeysFixture -CommandType Function" + Environment.NewLine +
                "$names = @(& $getParameterNames $command $false)" + Environment.NewLine +
                "[System.IO.File]::WriteAllLines($OutputPath, $names, [System.Text.UTF8Encoding]::new($false))" + Environment.NewLine +
                "} finally { if ($module) { Microsoft.PowerShell.Core\\Remove-Module $module -Force -ErrorAction SilentlyContinue } }",
                new UTF8Encoding(false));

            var run = new ExecutablePowerShellRunner(host, root).Run(
                new PowerShellRunRequest(
                    scriptPath,
                    new[] { Path.Combine(root, moduleName + ".psd1"), outputPath },
                    TimeSpan.FromSeconds(20)));
            AssertScriptSucceeded(run);
            Assert.Equal(new[] { "Keys" }, File.ReadAllLines(outputPath));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(PowerShellHosts))]
    public void RuntimeValueHelpers_IsolateBuiltinCmdletsFromTargetExports(string host)
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-doc-helper-isolation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var scriptPath = Path.Combine(root, "ValidateRuntimeHelperIsolation.ps1");
            var outputPath = Path.Combine(root, "tokens.txt");
            File.WriteAllText(
                scriptPath,
                "param([string]$OutputPath)" + Environment.NewLine +
                StopOnError + Environment.NewLine +
                EmbeddedScripts.Load("Scripts/Documentation/Export-HelpJson.RuntimeValueHelpers.ps1") +
                Environment.NewLine + "function global:Out-Null { throw 'Target Out-Null must not be invoked.' }" + Environment.NewLine +
                "$tokens = [System.Collections.Generic.List[object]]::new()" + Environment.NewLine +
                "if (-not (AddRuntimeNumericDefaultValueToken ([double]1.5) $tokens)) { throw 'Numeric token was not handled.' }" + Environment.NewLine +
                "[System.IO.File]::WriteAllText($OutputPath, [string]$tokens[0].kind + ':' + [string]$tokens[0].text, [System.Text.UTF8Encoding]::new($false))",
                new UTF8Encoding(false));

            var run = new ExecutablePowerShellRunner(host, root).Run(
                new PowerShellRunRequest(
                    scriptPath,
                    new[] { outputPath },
                    TimeSpan.FromSeconds(20)));
            AssertScriptSucceeded(run);
            Assert.Equal("Double:1.5", File.ReadAllText(outputPath));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    // Without this, a statement-terminating error such as a failed parameter binding still exits with code 0.
    private const string StopOnError = "$ErrorActionPreference = 'Stop'";

    private static void AssertScriptSucceeded(PowerShellRunResult run)
        => Assert.True(
            run.ExitCode == 0,
            $"Child script exited with code {run.ExitCode}.{Environment.NewLine}{run.StdErr}{Environment.NewLine}{run.StdOut}");

    private sealed class ExecutablePowerShellRunner : IPowerShellRunner
    {
        private readonly string _executable;
        private readonly string _workingDirectory;
        private readonly PowerShellRunner _inner = new();

        public ExecutablePowerShellRunner(string executable, string workingDirectory)
        {
            _executable = executable;
            _workingDirectory = workingDirectory;
        }

        public PowerShellRunResult Run(PowerShellRunRequest request)
            => _inner.Run(new PowerShellRunRequest(
                request.ScriptPath!, request.Arguments, request.Timeout, request.PreferPwsh,
                request.WorkingDirectory ?? _workingDirectory, request.EnvironmentVariables,
                _executable, request.CaptureOutput, request.CaptureError,
                request.OutputLineReceived, request.ErrorLineReceived));
    }
}
