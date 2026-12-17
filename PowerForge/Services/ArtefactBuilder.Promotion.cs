using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace PowerForge;

public sealed partial class ArtefactBuilder
{
    private static void RetryIo(Action operation)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { operation(); return; }
            catch (Exception ex) when (attempt < 4 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(40 << attempt);
            }
        }
    }

    private static void CleanupOwned(string path, Action<string> warn)
    {
        try
        {
            RetryIo(() =>
            {
                if (Directory.Exists(path))
                {
                    try { Directory.Delete(path, true); }
                    catch (UnauthorizedAccessException)
                    {
                        ValidateDirectoryTreeContainsNoReparsePoints(path);
                        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                        {
                            var attributes = File.GetAttributes(file);
                            if ((attributes & FileAttributes.ReadOnly) != 0)
                                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                        }
                        Directory.Delete(path, true);
                    }
                }
                else if (File.Exists(path))
                {
                    var attributes = File.GetAttributes(path);
                    if ((attributes & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) == FileAttributes.ReadOnly)
                        File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                    File.Delete(path);
                }
            });
        }
        catch (Exception ex) { warn($"Could not remove temporary artefact '{path}': {ex.Message}"); }
    }

    private static void ReplaceDirectory(string destination, Action<string> populate)
    {
        string root = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string parent = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("Cannot replace a filesystem root.");
        string workspace = Path.Combine(parent, ".pf-" + Guid.NewGuid().ToString("N"));
        string staged = Path.Combine(workspace, "out");
        Directory.CreateDirectory(workspace);
        bool retain = false;
        try
        {
            populate(staged);
            CommitOutput(root, staged, workspace, Array.Empty<string>(), Array.Empty<string>(), false, ref retain);
        }
        finally
        {
            if (!retain) CleanupOwned(workspace, message => System.Diagnostics.Trace.TraceWarning(message));
        }
    }

    // Only whole, relocatable layouts can be exchanged as a directory. Retained
    // output and explicitly addressed destinations have a different ownership scope.
    private static bool CanStageLayout(ArtefactConfiguration cfg)
    {
        bool Relative(string? value) => string.IsNullOrWhiteSpace(value) ||
            (!Path.IsPathRooted(PathValueResolver.Clean(value!)) && !value!.Contains(".."));
        return cfg.DoNotClear != true && Relative(cfg.RequiredModules.Path) &&
            Relative(cfg.RequiredModules.ModulesPath) &&
            (cfg.DirectoryOutput ?? Array.Empty<ArtefactCopyMapping>()).All(m => Relative(m?.Destination)) &&
            (cfg.FilesOutput ?? Array.Empty<ArtefactCopyMapping>()).All(m => Relative(m?.Destination));
    }

    private ArtefactBuildResult BuildAndPromote(string root, Func<string, ArtefactBuildResult> build)
    {
        root = PathNormalization.GetFullDirectoryPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parent = Path.GetDirectoryName(root);
        if (string.IsNullOrEmpty(parent) || !Path.IsPathRooted(parent))
            throw new InvalidOperationException($"Refusing to replace a filesystem root: {root}");
        string workspace = Path.Combine(parent!, ".pf-" + Guid.NewGuid().ToString("N"));
        string staged = Path.Combine(workspace, "out");
        Directory.CreateDirectory(workspace);
        bool retain = false;
        try
        {
            ArtefactBuildResult result = build(staged);
            string Rebase(string path) => IsSameOrBelowPath(path, staged)
                ? root + path.Substring(staged.Length) : path;
            var evidence = result.EvidencePaths.Select(path =>
                path.StartsWith(staged + ".", StringComparison.Ordinal) && Path.GetDirectoryName(path) == workspace
                    ? root + path.Substring(staged.Length) : path).ToArray();
            if (evidence.Any(path => IsSameOrBelowPath(path, workspace) || IsSameOrBelowPath(path, root)))
                throw new InvalidOperationException("Evidence would be lost during artefact promotion.");
            var final = new ArtefactBuildResult(result.Type, result.Id, root,
                result.Modules.Select(m => new ArtefactModuleEntry(m.Name, m.IsMainModule, m.Version, Rebase(m.Path))).ToArray(),
                result.CopiedItems.Select(c => new ArtefactCopyEntry(c.Source, Rebase(c.Destination), c.IsDirectory, c.IncludesDirectoryContents)).ToArray(),
                evidence, result.EntryPointRelativePath);
            CommitOutput(root, staged, workspace, result.EvidencePaths, evidence, false, ref retain);
            return final;
        }
        finally
        {
            if (!retain) CleanupOwned(workspace, _logger.Warn);
        }
    }

    private string[] BuildArchive(string destination, bool keepExisting, Func<string, string[]> build)
    {
        string parent = Path.GetDirectoryName(destination)!;
        if (!keepExisting && Directory.GetParent(parent) is null)
            throw new InvalidOperationException($"Refusing to clear root directory contents: {parent}");
        string workspace = Path.Combine(parent, ".pf-" + Guid.NewGuid().ToString("N"));
        string staged = Path.Combine(workspace, Path.GetFileName(destination));
        bool retain = false;
        Directory.CreateDirectory(workspace);
        try
        {
            string[] paths = build(staged);
            var evidence = paths.Select(path => path.StartsWith(staged + ".", StringComparison.Ordinal)
                && Path.GetDirectoryName(path) == workspace ? destination + path.Substring(staged.Length) : path).ToArray();
            if (evidence.Any(path => IsSameOrBelowPath(path, workspace)))
                throw new InvalidOperationException("Archive evidence must be a sibling of the archive.");
            // The archive and its evidence share a commit boundary with directory cleanup.
            using var gate = CreatePromotionMutex(parent);
            EnterPromotion(gate);
            try
            {
                CommitOutput(destination, staged, workspace, paths, evidence, true, ref retain);
                if (!keepExisting)
                {
                    string[] siblings = Directory.GetFiles(parent)
                        .Where(file => file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        .Where(file => !PathComparison.FileSystemAware.Equals(file, destination))
                        .Select(file => Path.GetFileName(file) + ".*").ToArray();
                    ClearDirectoryContentsSafe(parent, new[] { "*.zip" }.Concat(siblings)
                        .Concat(evidence.Select(path => Path.GetFileName(path)!)), false);
                }
            }
            finally { gate.ReleaseMutex(); }
            return evidence;
        }
        finally
        {
            if (!retain) CleanupOwned(workspace, _logger.Warn);
        }
    }

    private static void CommitOutput(string root, string staged, string workspace,
        string[] sources, string[] evidence, bool archive, ref bool retain)
    {
        var undo = new Stack<Action>();
        try
        {
            if (!archive)
            {
                if (Directory.Exists(root))
                {
                    string backup = Path.Combine(workspace, "previous");
                    RetryIo(() => Directory.Move(root, backup));
                    undo.Push(() => Directory.Move(backup, root));
                }
                RetryIo(() => Directory.Move(staged, root));
                undo.Push(() => Directory.Move(root, staged));
            }
            for (int i = 0; i < evidence.Length; i++)
            {
                string source = sources[i], target = evidence[i];
                if (source == target) continue;
                if (File.Exists(target))
                {
                    string backup = Path.Combine(workspace, "previous-" + i);
                    RetryIo(() => File.Move(target, backup));
                    undo.Push(() => File.Move(backup, target));
                }
                RetryIo(() => File.Move(source, target));
                undo.Push(() => File.Move(target, source));
            }
            if (archive) PromoteFile(staged, root);
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            while (undo.Count > 0)
            {
                try { RetryIo(undo.Pop()); }
                catch (Exception rollback) { errors.Add(rollback); }
            }
            if (errors.Count == 1) throw;
            retain = true;
            throw new AggregateException($"Artefact rollback incomplete. Recovery files retained at '{workspace}'.", errors);
        }
    }

    private static Mutex CreatePromotionMutex(string parent)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        string key = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
        byte[] hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(key));
        return new Mutex(false, "PowerForge-" + BitConverter.ToString(hash).Replace("-", ""));
    }

    private static void EnterPromotion(Mutex gate)
    {
        try
        {
            if (!gate.WaitOne(TimeSpan.FromMinutes(2)))
                throw new IOException("Timed out waiting for archive promotion.");
        }
        catch (AbandonedMutexException) { /* The previous process exited. This caller owns the mutex. */ }
    }

    private static void PromoteFile(string source, string destination)
    {
        if (!File.Exists(destination))
        {
            RetryIo(() => File.Move(source, destination));
            return;
        }

        string backup = Path.Combine(Path.GetDirectoryName(destination)!, ".pf-" + Guid.NewGuid().ToString("N"));
        try
        {
            RetryIo(() =>
            {
                if (File.Exists(backup)) throw new IOException($"Replacement backup already exists: {backup}");
                File.Replace(source, destination, backup);
            });
        }
        catch (Exception failure)
        {
            if (File.Exists(backup))
            {
                try { RetryIo(() => File.Move(backup, destination)); }
                catch (Exception rollback)
                {
                    throw new AggregateException($"Replacement failed. Recovery file retained at '{backup}'.", failure, rollback);
                }
            }
            throw;
        }
        CleanupOwned(backup, message => System.Diagnostics.Trace.TraceWarning(message));
    }
}
