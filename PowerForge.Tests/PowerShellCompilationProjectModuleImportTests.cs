using System.Reflection;

namespace PowerForge.Tests;

[Collection(ProcessEnvironmentCollection.Name)]
public sealed class PowerShellCompilationProjectModuleImportTests
{
    [WindowsFact]
    [Trait("Category", "PowerShellCompilerGate")]
    public void Project_CleanLegacyModuleImportCannotAcceptDeepPayloadErrors()
    {
        var fixture = Path.Combine(Path.GetTempPath(), "PFC", Guid.NewGuid().ToString("N").Substring(0, 16));
        var root = Path.Combine(fixture, new string('p', 225 - fixture.Length - 1));
        Directory.CreateDirectory(root);
        var name = "Legacy" + new string('m', 40);
        var module = Path.Combine(root, name + ".psm1");
        var manifest = Path.Combine(root, name + ".psd1");
        File.WriteAllText(module, "function Get-OwnedLegacyValue { return 42 }; Export-ModuleMember -Function Get-OwnedLegacyValue");
        File.WriteAllText(manifest, "@{ RootModule = '" + name + ".psm1'; ModuleVersion = '1.0.0'; " +
            "FunctionsToExport = @('Get-OwnedLegacyValue'); CmdletsToExport = @(); VariablesToExport = @(); AliasesToExport = @() }");
        Assert.True(root.Length < 260);
        Assert.True(module.Length >= 260);
        // This Windows PowerShell policy checks the file and cannot do so at such a path. A looser one just imports it.
        var policy = Environment.GetEnvironmentVariable("PSExecutionPolicyPreference");
        Environment.SetEnvironmentVariable("PSExecutionPolicyPreference", "RemoteSigned");
        try
        {
            var import = typeof(PowerShellCompilationProjectWorkflowService).GetMethod("ImportModule", BindingFlags.Static | BindingFlags.NonPublic)!;

            var failure = Assert.Throws<TargetInvocationException>(() => import.Invoke(null, new object[] { manifest, "net472" }));

            var error = Assert.IsType<InvalidOperationException>(failure.InnerException);
            Assert.Contains("Clean module import failed", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PSExecutionPolicyPreference", policy);
            Directory.Delete(fixture, recursive: true);
        }
    }
}
