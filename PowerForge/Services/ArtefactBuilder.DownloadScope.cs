using System;
using System.Collections.Generic;
using System.IO;

namespace PowerForge;

public sealed partial class ArtefactBuilder
{
    private readonly DownloadScope? _downloads;

    internal ArtefactBuilder(ILogger logger, DownloadScope downloads) : this(logger)
        => _downloads = downloads;

    // One sequential artefact loop shares the same immutable plan references. Never use
    // an output directory as a source: finalization may sign or otherwise change it.
    internal sealed class DownloadScope : IDisposable
    {
        private readonly ILogger _logger;
        private readonly Dictionary<(RequiredModuleReference Module, ModuleSaveTool Tool),
            (string Root, string Folder, string? Version)> _saved = new();

        internal DownloadScope(ILogger logger) => _logger = logger;

        internal static bool Eligible(string? repository, RepositoryCredential? credential, RequiredModulesSource source)
            => source == RequiredModulesSource.Download && credential is null &&
               string.Equals(repository, PSGalleryName, StringComparison.OrdinalIgnoreCase);

        internal ArtefactModuleEntry Copy(RequiredModuleReference module, ModuleSaveTool tool,
            string destinationRoot, Func<string, (string Folder, string? Version)> download)
        {
            string name = module.ModuleName.Trim();
            var key = (module, tool);
            if (!_saved.TryGetValue(key, out var saved))
            {
                string root = CreateDownloadRoot();
                try
                {
                    var result = download(root);
                    saved = (root, result.Folder, result.Version);
                    _saved.Add(key, saved);
                }
                catch
                {
                    CleanupOwned(root, _logger.Warn);
                    throw;
                }
            }
            else
            {
                _logger.Info($"Reusing required module '{name}' from this build.");
            }

            return CopyDownload(name, saved.Folder, saved.Version, destinationRoot);
        }

        public void Dispose()
        {
            foreach (var saved in _saved.Values)
                CleanupOwned(saved.Root, _logger.Warn);
            _saved.Clear();
        }
    }

    private static string CreateDownloadRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "PowerForge", "artefacts", "saved", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static ArtefactModuleEntry CopyDownload(string name, string folder, string? version, string destinationRoot)
    {
        string dest = Path.Combine(destinationRoot, name);
        CopyDirectory(folder, dest, excludeBuildHostMetadata: true);
        return new ArtefactModuleEntry(name, isMainModule: false, version: version, path: dest);
    }
}
