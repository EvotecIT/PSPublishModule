namespace PowerForge.Tests;

public sealed class PathContainmentTests
{
    [Theory]
    [InlineData("site", PathRootMatch.IncludeRoot, true)]
    [InlineData("site", PathRootMatch.ExcludeRoot, false)]
    [InlineData("site/", PathRootMatch.ExcludeRoot, false)]
    [InlineData("site/page/index.html", PathRootMatch.ExcludeRoot, true)]
    [InlineData("site-old", PathRootMatch.IncludeRoot, false)]
    [InlineData("site-old/index.html", PathRootMatch.IncludeRoot, false)]
    [InlineData("site/../outside.txt", PathRootMatch.IncludeRoot, false)]
    [InlineData("site/page/../index.html", PathRootMatch.ExcludeRoot, true)]
    public void IsWithin_RequiresSeparatorBoundaryAndHonorsRootMatch(string relativeCandidate, PathRootMatch rootMatch, bool expected)
    {
        var baseDirectory = Path.Combine(Path.GetTempPath(), "pf-containment");
        var root = Path.Combine(baseDirectory, "site") + Path.DirectorySeparatorChar;
        var candidate = Path.Combine(baseDirectory, relativeCandidate.Replace('/', Path.DirectorySeparatorChar));

        Assert.Equal(expected, PathContainment.IsWithin(root, candidate, rootMatch));
    }

    [Fact]
    public void ResolveRelativeWithin_RejectsEscapesAndRootedPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), "pf-containment", "site");

        Assert.Equal(
            Path.Combine(root, "assets", "app.js"),
            PathContainment.ResolveRelativeWithin(root, Path.Combine("assets", "app.js"), "outside"));
        Assert.Throws<InvalidOperationException>(() => PathContainment.ResolveRelativeWithin(root, "../secrets.txt", "outside"));
        Assert.Throws<InvalidOperationException>(() => PathContainment.ResolveRelativeWithin(root, "C:\\Windows\\win.ini", "outside"));
        Assert.Throws<InvalidOperationException>(() => PathContainment.ResolveRelativeWithin(root, "/etc/passwd", "outside"));
    }

    [Theory]
    [InlineData("..", true)]
    [InlineData("../x", true)]
    [InlineData("a\\..\\..\\x", true)]
    [InlineData("C:x", true)]
    [InlineData("/x", true)]
    [InlineData("..cache/x", false)]
    [InlineData("a/b..c", false)]
    [InlineData("a/./b", false)]
    public void IsRelativeEscape_MatchesWholeParentSegmentsOnly(string relativePath, bool expected)
        => Assert.Equal(expected, PathContainment.IsRelativeEscape(relativePath));

    [Fact]
    public void TrimTrailingSeparators_KeepsRootsIntact()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        var directory = Path.Combine(root, "pf-trim");

        Assert.Equal(root, PathNormalization.TrimTrailingSeparators(root));
        Assert.Equal(directory, PathNormalization.TrimTrailingSeparators(directory + Path.DirectorySeparatorChar + Path.DirectorySeparatorChar));
        Assert.Equal(root, PathNormalization.GetFullDirectoryPath(root));
    }
}
