namespace PowerForge;

public sealed partial class DotnetPublisher
{
    // An SDK build of a referenced project embeds obj/Release/<tfm> in the portable
    // PDB. The isolated SDK layout uses obj/<project>/release_<tfm> instead. Align
    // debug paths only for projects already mapping both roots to this layout.
    internal static string? GeneratedSourceMap(string project, string framework, string configuration,
        string artifacts, ProjectBuildContext evaluation)
    {
        if (configuration != "Release" || !framework.StartsWith("net", StringComparison.Ordinal) ||
            framework.Any(c => !char.IsLetterOrDigit(c) && c != '.') ||
            string.IsNullOrWhiteSpace(evaluation.ProjectAssetsFile)) return null;

        var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var obj = Path.Combine(artifacts, "obj") + Path.DirectorySeparatorChar;
        var name = Path.GetFileNameWithoutExtension(project);
        var assets = Path.Combine(obj, name, "project.assets.json");
        if (!string.Equals(assets, evaluation.ProjectAssetsFile, comparison)) return null;
        var map = evaluation.PathMap.Trim().TrimEnd(',');
        var prefix = obj + "=/_/obj/,";
        const string suffix = "=/_/";
        if (!map.StartsWith(prefix, comparison) || !map.EndsWith(suffix, StringComparison.Ordinal) ||
            map.Length <= prefix.Length + suffix.Length || !CanTransportMap(map) ||
            map.Contains(",,") || map.Contains("==")) return null;

        var root = map.Substring(prefix.Length, map.Length - prefix.Length - suffix.Length);
        if (root.IndexOfAny(new[] { ',', '=' }) >= 0 || !root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) ||
            !project.StartsWith(root, comparison) || !CanTransportMap(project) || project.IndexOfAny(new[] { ',', '=' }) >= 0)
            return null;
        var relative = project.Substring(root.Length, project.Length - root.Length - Path.GetFileName(project).Length);
        // The SDK omits the framework pivot for single-target projects.
        if (string.IsNullOrWhiteSpace(evaluation.IntermediateOutputPath)) return null;
        var intermediate = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, evaluation.IntermediateOutputPath))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var release = Path.Combine(obj, name, "release");
        if (!string.Equals(intermediate, release, comparison) &&
            !string.Equals(intermediate, release + "_" + framework, comparison)) return null;
        return intermediate + Path.DirectorySeparatorChar +
            "=/_/" + relative.Replace('\\', '/') + "obj/Release/" + (evaluation.AppendFramework ? framework + "/" : "");
    }

    private static bool CanTransportMap(string value) =>
        !value.Any(c => char.IsControl(c) || c is '"' or '%' or ';') &&
        !value.Contains("@(") && !value.Contains("$(");

    internal sealed class PublishArguments : IDisposable
    {
        private readonly string? response;
        private readonly FileStream? readLock;
        internal IReadOnlyList<string> Values { get; }

        internal PublishArguments(IReadOnlyList<string> arguments)
        {
            Values = arguments;
            var map = arguments.SingleOrDefault(a => a.StartsWith("-p:PathMap=", StringComparison.Ordinal));
            if (map == null || map.Length < 16000) return;
            if (!CanTransportMap(map.Replace("%2C", ",")) || map.EndsWith("\\", StringComparison.Ordinal))
                throw new InvalidOperationException("The long compiler path map cannot be represented safely in a response file.");

            var path = Path.Combine(Path.GetTempPath(), $"pf-pathmap-{Guid.NewGuid():N}.rsp");
            try
            {
                var contents = System.Text.Encoding.UTF8.GetBytes("\"" + map + "\"" + Environment.NewLine);
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    response = path;
                    file.Write(contents, 0, contents.Length);
                }
                readLock = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (!File.ReadAllBytes(path).SequenceEqual(contents))
                    throw new IOException("The compiler path map changed before publish.");
                Values = arguments.Select(a => a == map ? "@" + path : a).ToArray();
            }
            catch
            {
                try { Dispose(); }
                catch (IOException) { /* Preserve the setup failure. */ }
                catch (UnauthorizedAccessException) { /* Preserve the setup failure. */ }
                throw;
            }
        }

        public void Dispose()
        {
            readLock?.Dispose();
            if (response != null) File.Delete(response);
        }
    }
}
