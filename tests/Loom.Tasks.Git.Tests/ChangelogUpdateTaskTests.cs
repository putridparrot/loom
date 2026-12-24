using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Git.Tests;

public sealed class ChangelogUpdateTaskTests : IDisposable
{
    private const string Commit = "0123456789012345678901234567890123456789";
    private static readonly string[] Groups = ["Breaking changes", "Added", "Fixed"];

    private readonly string _root = Directory.CreateTempSubdirectory("loom-changelog-tests-").FullName;
    private string _file = "CHANGELOG.md";

    public ChangelogUpdateTaskTests()
    {
        GitTestRepository.InitWithOneCommit(_root);
        GitTestRepository.RunGit(_root, "config", "core.autocrlf", "false");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task MakesTheChangelog_GroupedByType_OldestFirst()
    {
        Log("feat: a", "docs: not listed", "fix(api): b", "tidy up", "feat: c", "perf!: d\n\nBREAKING CHANGE: e\nis gone", "feat: List<T> and `List<T>`");

        Assert.Equal("5", await UpdateAsync());

        Assert.Equal(
            """
            # Changelog

            ## Unreleased

            ### Breaking changes

            - d
              e is gone

            ### Added

            - a
            - c
            - List\<T> and `List<T>`

            ### Fixed

            - **api:** b

            """.ReplaceLineEndings("\n"), WithoutMarker());
    }

    [Fact]
    public async Task RunAgain_AddsOnlyWhatsNew_AndKeepsEditsAndDeletions()
    {
        Log("feat: a", "feat: b");
        await UpdateAsync();
        Write(Read().Replace("- a\n", "").Replace("- b", "- B, reworded"));

        var edited = Read();
        Assert.Equal("0", await UpdateAsync());
        Assert.Equal(edited, Read());

        // Committing the update isn't an entry, whatever its message.
        GitTestRepository.RunGit(_root, "add", ".");
        Log("feat: update the changelog", "feat: c");
        Assert.Equal("1", await UpdateAsync());
        Assert.EndsWith("### Added\n\n- B, reworded\n- c\n", Read());
    }

    [Fact]
    public async Task StartsAtTheLastRelease_EvenIfItWasUpdatedBefore()
    {
        Log("feat: old");
        await UpdateAsync();
        Log("feat: released without an entry");
        GitTestRepository.RunGit(_root, "tag", "v1.0.0");
        GitTestRepository.RunGit(_root, "tag", "other-v9.0.0");
        Write(Read().Replace("## Unreleased", "## 1.0.0"));
        Log("fix: new");

        await UpdateAsync();

        Assert.Equal("# Changelog\n\n## Unreleased\n\n### Fixed\n\n- new\n\n## 1.0.0\n\n### Added\n\n- old\n", WithoutMarker());
    }

    [Fact]
    public async Task ACommitItWasUpdatedAtThatIsGone_StartsAtTheRelease_WithoutRepeatingEntries()
    {
        Log("feat: a");
        Write($"# Changelog\n\n<!-- changelog-update: {Commit} -->\n## Unreleased\n\n### Added\n\n- a\n");
        Log("feat: b");

        Assert.Equal("1", await UpdateAsync());

        Assert.EndsWith("- a\n- b\n", Read());
        Assert.DoesNotContain(Commit, Read());
    }

    [Fact]
    public async Task ACommitThatWroteItsOwnEntry_IsLeftOut()
    {
        Write("# Changelog\n\n## Unreleased\n\n- Paging, in my own words.\n");
        GitTestRepository.RunGit(_root, "add", ".");
        Log("feat: paging");

        Assert.Equal("0", await UpdateAsync());
    }

    [Fact]
    public async Task ACommitAndItsRevert_CancelOut_UnlessThatIsRevertedToo()
    {
        Log("feat: a");
        GitTestRepository.RunGit(_root, "tag", "start");
        CommitFile("b.txt", "feat: b");
        GitTestRepository.RunGit(_root, "revert", "--no-edit", "HEAD");
        Assert.Equal("1", await UpdateAsync());
        Assert.DoesNotContain("- b", Read());

        File.Delete(Path.Combine(_root, _file));
        GitTestRepository.RunGit(_root, "revert", "--no-edit", "HEAD");
        Assert.Equal("2", await UpdateAsync());
        Assert.Contains("- b", Read());
    }

    [Fact]
    public async Task EachProject_HasItsOwnChangelog_WithPaths()
    {
        CommitFile("src/Api/a.cs", "feat: api");
        CommitFile("apps/web/a.ts", "feat: web");
        _file = "src/Api/CHANGELOG.md";

        await UpdateAsync(new ChangelogUpdateTask { File = _file, TagPrefix = "api/v", Paths = ["src/Api/**"] });

        Assert.EndsWith("### Added\n\n- api\n", Read());
    }

    [Fact]
    public async Task Sections_ReplaceTheTypesAndHeadings()
    {
        Log("feat: a", "docs: b", "fix: c");

        await UpdateAsync(new ChangelogUpdateTask { Sections = ["docs=Documentation", "feat=New"] });

        Assert.EndsWith("### Documentation\n\n- b\n\n### New\n\n- a\n", Read());
        Assert.Contains("'docs'", (await Assert.ThrowsAsync<LoomTaskException>(() => UpdateAsync(new ChangelogUpdateTask { Sections = ["docs"] }))).Message);
    }

    [Fact]
    public async Task KeepsLineEndingsAndTheByteOrderMark()
    {
        File.WriteAllText(Path.Combine(_root, _file), "# Changelog\r\n\r\n## 1.0.0\r\n\r\n- é\r\n", new System.Text.UTF8Encoding(true));
        Log("feat: a");

        await UpdateAsync();

        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(Path.Combine(_root, _file))[..3]);
        Assert.DoesNotContain("\n", Read().Replace("\r\n", ""));
        Assert.EndsWith("- a\r\n\r\n## 1.0.0\r\n\r\n- é\r\n", Read());
    }

    [Theory]
    [InlineData("# Changelog\n\n## Unreleased\n\n- By hand.\n\n## 1.0.0\n\n- x\n", "# Changelog\n\n@## Unreleased\n\n- By hand.\n\n### Added\n\n- new\n\n## 1.0.0\n\n- x\n")]
    [InlineData("# Changelog\n\n## [Unreleased]\n\n### Fixed\n\n- x\n\n[Unreleased]: http://x\n", "# Changelog\n\n@## [Unreleased]\n\n### Added\n\n- new\n\n### Fixed\n\n- x\n\n[Unreleased]: http://x\n")]
    [InlineData("# Changelog\n\n## Unreleased\n\n### ADDED\n### Removed\n- y\n", "# Changelog\n\n@## Unreleased\n\n### ADDED\n\n- new\n### Removed\n- y\n")]
    [InlineData("# Changelog\n\nAll changes.\n\n## [1.0.0] - 2024-01-31\n\n- x\n", "# Changelog\n\nAll changes.\n\n@## [Unreleased]\n\n### Added\n\n- new\n\n## [1.0.0] - 2024-01-31\n\n- x\n")]
    [InlineData("# Changelog\n\n```\n## Unreleased\n```\n\n## 1.0.0\n", "# Changelog\n\n```\n## Unreleased\n```\n\n@## Unreleased\n\n### Added\n\n- new\n\n## 1.0.0\n")]
    [InlineData("# Changelog", "# Changelog\n\n@## Unreleased\n\n### Added\n\n- new\n")]
    public void Add_LeavesTheRestAsItIs(string text, string expected)
    {
        var (actual, added) = Changelog.Add(text, Commit, Groups, [("Added", "- new")]);

        Assert.Equal(1, added);
        Assert.Equal(expected.Replace("@", $"<!-- changelog-update: {Commit} -->\n"), actual);
        Assert.Equal((actual, 0), Changelog.Add(actual, Commit, Groups, [("Added", "- new")]));
    }

    private void Log(params string[] messages)
    {
        foreach (var message in messages)
        {
            GitTestRepository.RunGit(_root, "commit", "-q", "--allow-empty", "-m", message);
        }
    }

    private void CommitFile(string file, string message)
    {
        var path = Path.Combine(_root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, message);
        GitTestRepository.RunGit(_root, "add", file);
        GitTestRepository.RunGit(_root, "commit", "-q", "-m", message);
    }

    private string Read() => File.ReadAllText(Path.Combine(_root, _file));

    private void Write(string text) => File.WriteAllText(Path.Combine(_root, _file), text);

    private string WithoutMarker() => string.Join('\n', Read().Split('\n').Where(line => !line.StartsWith("<!--", StringComparison.Ordinal)));

    private async Task<string> UpdateAsync(ChangelogUpdateTask? task = null)
    {
        var workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance };
        await (task ?? new ChangelogUpdateTask()).ExecuteAsync(
            new StepContext { Workflow = workflow, DisplayName = "changelog-update", Inputs = new Dictionary<string, string>() }, CancellationToken.None);
        return workflow.Variables["changelog_added"];
    }
}
