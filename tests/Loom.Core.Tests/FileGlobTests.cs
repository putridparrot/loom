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

    [Theory]
    [InlineData("*.{md,nupkg}", "a.nupkg|a.symbols.nupkg|readme.md")]
    [InlineData("a{,.symbols}.nupkg", "a.nupkg|a.symbols.nupkg")]
    [InlineData("{sub/**/*.{txt,none},*.md}", "readme.md|sub/deeper/c.txt")]
    [InlineData("{sub,other}/{b,x}.nupkg", "sub/b.nupkg")]
    [InlineData("{sub}/b.nupkg", "")]
    [InlineData("{sub/b.nupkg", "")]
    public void Match_BracesMeanEither(string pattern, string expected) =>
        Assert.Equal(expected, string.Join("|", FileGlob.Match(_root, [pattern])).Replace('\\', '/'));

    [Fact]
    public void Match_BracesInAnExclude() => Assert.Equal(["readme.md"], FileGlob.Match(_root, ["!**/*.{nupkg,txt}"]));

    [Fact]
    public void Match_BracesWithoutAComma_ArePartOfTheName()
    {
        File.WriteAllText(Path.Combine(_root, "{x}.md"), "");

        Assert.Equal(["{x}.md"], FileGlob.Match(_root, ["{x}.md"]));
    }

    [Fact]
    public void Expand_BracesMeanEither_WithOrWithoutWildcards()
    {
        Assert.Equal([Path.Combine(_root, "a.nupkg"), Path.Combine(_root, "a.symbols.nupkg"), Path.Combine(_root, "readme.md")], FileGlob.Expand(_root, "*.{nupkg,md}"));
        Assert.Equal([Path.Combine(_root, "x.nupkg"), Path.Combine(_root, "x.snupkg")], FileGlob.Expand(_root, "x.{snupkg,nupkg}"));
    }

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
    [InlineData("{../x,*.md}")]
    [InlineData("sub/{*.md,../../x}")]
    [InlineData("{.,x}./x")]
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
