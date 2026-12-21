namespace Loom.Core.Tests;

public sealed class FileGlobTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-glob-").FullName;

    public FileGlobTests()
    {
        foreach (var file in new[] { "a.nupkg", "a.symbols.nupkg", "sub/b.nupkg", "sub/deeper/c.txt", "readme.md" })
        {
            var path = Path.Combine(_root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file);
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Match_IncludesAndExcludes() =>
        Assert.Equal(
            ["a.nupkg", Path.Combine("sub", "b.nupkg")],
            FileGlob.Match(_root, ["**/*.nupkg", "!**/*.symbols.nupkg"]));

    [Fact]
    public void Match_StarStaysInOneFolder() => Assert.Equal(["a.nupkg", "a.symbols.nupkg"], FileGlob.Match(_root, ["*.nupkg"]));

    [Fact]
    public void Match_OnlyExcludesMeansEverythingElse() =>
        Assert.Equal(["a.nupkg", "a.symbols.nupkg", "readme.md"], FileGlob.Match(_root, ["!sub/**"]));

    [Fact]
    public void Match_NoPatternsMeansEverything() => Assert.Equal(5, FileGlob.Match(_root, []).Count);

    [Theory]
    [InlineData("../*.txt")]
    [InlineData("sub/../../x")]
    [InlineData("!../x")]
    public void Match_RejectsAPatternLeavingTheDirectory(string pattern) =>
        Assert.Contains("stay inside", Assert.Throws<LoomTaskException>(() => FileGlob.Match(_root, [pattern])).Message);

    [Fact]
    public void Match_RejectsAnAbsolutePattern() =>
        Assert.Throws<LoomTaskException>(() => FileGlob.Match(_root, [Path.Combine(_root, "*.md")]));

    [Fact]
    public void Expand_MatchesARelativeOrAbsolutePattern()
    {
        Assert.Equal([Path.Combine(_root, "sub", "b.nupkg")], FileGlob.Expand(_root, "sub/*.nupkg"));
        Assert.Equal([Path.Combine(_root, "sub", "b.nupkg")], FileGlob.Expand(Path.GetTempPath(), Path.Combine(_root, "**", "b.nupkg")));
    }

    [Fact]
    public void Expand_ReturnsAPathWithoutWildcardsAsIs() =>
        Assert.Equal([Path.Combine(_root, "not-there.nupkg")], FileGlob.Expand(_root, "not-there.nupkg"));

    [Fact]
    public void Expand_IsEmptyWhenTheFolderIsMissing() => Assert.Empty(FileGlob.Expand(_root, "missing/*.nupkg"));

    [Fact]
    public void Match_ThrowsForAMissingDirectory() =>
        Assert.Contains("not found", Assert.Throws<LoomTaskException>(() => FileGlob.Match(Path.Combine(_root, "missing"), ["*"])).Message);
}
