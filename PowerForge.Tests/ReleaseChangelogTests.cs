using System.Text;

namespace PowerForge.Tests;

public sealed class ReleaseChangelogTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("powerforge-changelog-").FullName;
    private static readonly DateTimeOffset ReleaseDate = new(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Prepare_PreservesNotesAndHistoryUntilApplied()
    {
        const string notes = "#### Added\n\n- A workflow.\n\n| Package | Change |\n| --- | --- |";
        string before = "# Changelog\n\n### Unreleased\n\n" + notes + "\n\n### 1.2.2\n\n- Older.\n";
        string path = Write(before.Replace("\n", "\r\n"), bom: true);
        byte[] original = File.ReadAllBytes(path);
        var prepared = Prepare();

        Assert.Equal(notes, prepared.Notes);
        Assert.Equal(original, File.ReadAllBytes(path));

        prepared.Apply();

        byte[] updated = File.ReadAllBytes(path);
        Assert.Equal(new byte[] { 0xef, 0xbb, 0xbf }, updated[..3]);
        Assert.Equal(("# Changelog\n\n### Unreleased\n\n### 1.2.3 - 2026-12-03\n\n" +
            notes + "\n\n### 1.2.2\n\n- Older.\n").Replace("\n", "\r\n"), File.ReadAllText(path));

        var resumed = Prepare();
        Assert.Equal(notes, resumed.Notes);
        resumed.Apply();
        Assert.Equal(updated, File.ReadAllBytes(path));
    }

    [Fact]
    public void Prepare_RejectsEmptyOrConflictingEntriesWithoutMutatingTheFile()
    {
        var path = Write("### Unreleased\n\n<!-- - Add notes here -->\n\n### 1.2.2\n\n- Older.\n");
        var missing = Assert.Throws<ReleasePreflightException>(() => Prepare());
        Assert.Contains("Add release notes under ### Unreleased", missing.Message);

        const string conflict = "### Unreleased\n\n- New notes.\n\n### 1.2.3 - 2026-12-03\n\n- Existing notes.\n";
        File.WriteAllText(path, conflict);
        var error = Assert.Throws<ReleasePreflightException>(() => Prepare());
        Assert.Contains("Merge the entries into one section", error.Message);
        Assert.Equal(conflict, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("|Package|Change|\n|---|---|\n|Core|Fixed a bug|")]
    [InlineData("Package|Change\n---|---\nCore|Fixed a bug")]
    public void Prepare_PromotesCompactTablesIntoAnExistingEmptyVersionSection(string notes)
    {
        string before = "### Unreleased\n\n" + notes + "\n\n### 1.2.3\n\n<!-- Placeholder -->\n\n### 1.2.2\n\n- Older.\n";
        string path = Write(before);
        var prepared = Prepare();

        Assert.Equal(notes, prepared.Notes);
        prepared.Apply();

        Assert.Equal("### Unreleased\n\n### 1.2.3\n\n" + notes + "\n\n### 1.2.2\n\n- Older.\n", File.ReadAllText(path));
        Assert.Equal(notes, Prepare().Notes);
    }

    [Fact]
    public void Apply_LeavesConcurrentChangelogEditsIntact()
    {
        const string first = "### Unreleased\n\n- New notes.\n";
        var path = Write(first);
        var prepared = Prepare();
        const string changed = "### Unreleased\n\n- New notes.\n- Added during publication.\n";
        File.WriteAllText(path, changed);

        Assert.Throws<ReleasePreflightException>(() => prepared.Apply());
        Assert.Equal(changed, File.ReadAllText(path));
    }

    [Fact]
    public void Apply_KeepsAnUnexpectedBackupAndBlocksFinalization()
    {
        var path = Write("### Unreleased\n\n- Prepared notes.\n");
        var prepared = Prepare();
        prepared.Apply();

        // Simulate a competing edit captured by the atomic replacement's backup.
        const string concurrentEdit = "### Unreleased\n\n- Other notes.\n";
        File.WriteAllText(prepared.BackupPath, concurrentEdit);
        var resumed = Prepare();
        var error = Assert.Throws<ReleasePreflightException>(() => resumed.Apply(prepared.OriginalHash));

        Assert.Contains("saved edits", error.NextAction);
        Assert.Equal(concurrentEdit, File.ReadAllText(prepared.BackupPath));
        Assert.Contains("### 1.2.3 - 2026-12-03", File.ReadAllText(path));
    }

    private ReleaseChangelog Prepare()
        => ReleaseChangelog.Prepare(new ReleaseChangelogConfiguration { RequireEntries = true }, _root, "1.2.3", ReleaseDate);

    private string Write(string text, bool bom = false)
    {
        var path = Path.Combine(_root, "CHANGELOG.MD");
        File.WriteAllText(path, text, new UTF8Encoding(bom));
        return path;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
