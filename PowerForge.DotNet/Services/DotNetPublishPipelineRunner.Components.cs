namespace PowerForge;

public sealed partial class DotNetPublishPipelineRunner
{
    private const string NativeAotArgument = "/p:PublishAot=true";

    private void WriteComponents(
        DotNetPublishPlan plan,
        DotNetPublishTargetPlan target,
        string framework,
        string runtime,
        DotNetPublishStyle style,
        string publishDir)
    {
        string program = ResolvePublishedProgram(target, publishDir, runtime) is { } path
            ? Path.GetFileName(path)
            : target.Name;
        if (program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            program = Path.GetFileNameWithoutExtension(program);

        DotNetPublishComponents.Write(
            target.Publish.Components!,
            plan.ProjectRoot,
            ResolveProjectAssetsFile(plan, target, framework, runtime, style),
            framework,
            runtime,
            style,
            program,
            ResolvePublishReleaseVersion(plan, target.Name, framework, runtime, style) ?? target.Version,
            publishDir);
    }

    private string ResolveProjectAssetsFile(
        DotNetPublishPlan plan,
        DotNetPublishTargetPlan target,
        string framework,
        string runtime,
        DotNetPublishStyle style)
    {
        string directory = Path.GetDirectoryName(target.ProjectPath)!;
        string value = EvaluatePublishProperty(plan, target, framework, runtime, style, "ProjectAssetsFile");
        return value.Length == 0
            ? Path.Combine(directory, "obj", "project.assets.json")
            : Path.GetFullPath(Path.Combine(directory, value));
    }

    /// <summary>
    /// Leaves out the command-line <c>PublishAot</c> when the project sets it itself. A command-line property also
    /// reaches every referenced project, and restore fails for a library that targets .NET Standard or .NET Framework too.
    /// </summary>
    private void KeepNativeAotInProject(
        List<string> publishArguments,
        DotNetPublishPlan plan,
        DotNetPublishTargetPlan target,
        string framework,
        string runtime,
        DotNetPublishStyle style)
    {
        if (publishArguments.Contains(NativeAotArgument) && ProjectSetsNativeAot(plan, target, framework, runtime, style))
            publishArguments.Remove(NativeAotArgument);
    }

    /// <summary>Does the same for a restore, which one project can share between several targets and styles.</summary>
    private void KeepNativeAotInProject(
        List<string> restoreArguments,
        DotNetPublishPlan plan,
        string projectPath,
        string framework,
        string runtime)
    {
        if (!restoreArguments.Contains(NativeAotArgument)) return;

        var native = plan.Targets
            .Where(target => string.Equals(target.ProjectPath, projectPath, StringComparison.OrdinalIgnoreCase))
            .SelectMany(target => (target.RestoreCombinations is { Length: > 0 } ? target.RestoreCombinations : target.Combinations ?? Array.Empty<DotNetPublishTargetCombination>())
                .Where(combination => combination.Style is DotNetPublishStyle.AotSpeed or DotNetPublishStyle.AotSize)
                .Where(combination => string.Equals(combination.Runtime, runtime, StringComparison.OrdinalIgnoreCase))
                .Where(combination => string.Equals(combination.Framework, framework, StringComparison.OrdinalIgnoreCase))
                .Select(combination => (Target: target, combination.Style)))
            .Distinct()
            .ToArray();
        if (native.Length > 0 && native.All(item => ProjectSetsNativeAot(plan, item.Target, framework, runtime, item.Style)))
            restoreArguments.Remove(NativeAotArgument);
    }

    private bool ProjectSetsNativeAot(
        DotNetPublishPlan plan,
        DotNetPublishTargetPlan target,
        string framework,
        string runtime,
        DotNetPublishStyle style)
        // A value from the configuration would answer for the project, and it is there on purpose.
        => !BuildPublishMsBuildProperties(plan, target, framework, runtime, style).Keys
               .Contains("PublishAot", StringComparer.OrdinalIgnoreCase) &&
           EvaluatePublishProperty(plan, target, framework, runtime, style, "PublishAot")
               .Equals("true", StringComparison.OrdinalIgnoreCase);

    private string EvaluatePublishProperty(
        DotNetPublishPlan plan,
        DotNetPublishTargetPlan target,
        string framework,
        string runtime,
        DotNetPublishStyle style,
        string property)
    {
        var arguments = new List<string>
        {
            "msbuild",
            target.ProjectPath,
            "-nologo",
            "-getProperty:" + property,
            "-p:Configuration=" + plan.Configuration,
            "-p:TargetFramework=" + framework,
            "-p:RuntimeIdentifier=" + runtime
        };
        arguments.AddRange(BuildMsBuildPropertyArgs(BuildPublishMsBuildProperties(plan, target, framework, runtime, style)));
        var result = _processExecutor.RunCancellableProcess("dotnet", plan.ProjectRoot, arguments, plan.EnvironmentVariables);
        return result.ExitCode == 0 ? (result.StdOut ?? string.Empty).Trim() : string.Empty;
    }
}
