using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Git.Tests;

public class GitVersionTaskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-git-version-tests-").FullName;
    private readonly string _repo;
    private int _commits = 1;

    public GitVersionTaskTests()
    {
        _repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(_repo);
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
    public async Task ExecuteAsync_UsesTheTagOnTheCommit()
    {
        GitTestRepository.RunGit(_repo, "tag", "v1.2.0");

        var variables = await RunAsync(new GitVersionTask { Directory = "repo" });

        Assert.Equal("1.2.0", variables["build_version"]);
        Assert.Equal("1.2.0", variables["build_version_core"]);
        Assert.Equal("", variables["build_prerelease"]);
        Assert.Equal("0", variables["build_height"]);
        Assert.Equal("v1.2.0", variables["build_tag"]);
    }

    [Fact]
    public async Task ExecuteAsync_BumpsThePatchAfterARelease()
    {
        GitTestRepository.RunGit(_repo, "tag", "v1.2.0");
        Commit(3);

        var variables = await RunAsync(new GitVersionTask { Directory = "repo" });

        Assert.Equal("1.2.1-alpha.3", variables["build_version"]);
        Assert.Equal("1.2.1", variables["build_version_core"]);
        Assert.Equal("alpha.3", variables["build_prerelease"]);
        Assert.Equal("3", variables["build_height"]);
        Assert.Equal("v1.2.0", variables["build_tag"]);
    }

    [Theory]
    [InlineData("minor", "1.3.0-beta.2")]
    [InlineData("major", "2.0.0-beta.2")]
    [InlineData("Patch", "1.2.1-beta.2")]
    public async Task ExecuteAsync_BumpsWhatIncrementSays(string increment, string expected)
    {
        GitTestRepository.RunGit(_repo, "tag", "v1.2.0");
        Commit(2);

        var variables = await RunAsync(new GitVersionTask { Directory = "repo", Increment = increment, PrereleaseLabel = "beta" });

        Assert.Equal(expected, variables["build_version"]);
    }

    [Theory]
    [InlineData("v1.2.0", "1.2.1-alpha.2", "fix: a", "tidy up")]
    [InlineData("v1.2.0", "1.3.0-alpha.3", "fix: a", "feat(api): b", "docs: c")]
    [InlineData("v1.2.0", "2.0.0-alpha.3", "fix!: a", "feat: b", "docs: c")]
    [InlineData("v1.2.0", "2.0.0-alpha.1", "fix: a\n\nBREAKING CHANGE: b")]
    [InlineData("v0.2.0", "0.3.0-alpha.1", "feat!: a")]
    [InlineData("v0.2.3", "0.2.4-alpha.1", "fix: a")]
    [InlineData("v2.0.0-rc.1", "2.0.0-rc.1.1", "feat!: a")]
    [InlineData("v1.2.0", "1.2.0")]
    [InlineData(null, "0.1.0-alpha.2", "feat: a")]
    public async Task ExecuteAsync_BumpsWhatTheMessagesSay_WithConventional(string? tag, string expected, params string[] messages)
    {
        // One before the tag doesn't count.
        GitTestRepository.RunGit(_repo, "commit", "--amend", "-m", "chore: start");
        if (tag is not null)
        {
            GitTestRepository.RunGit(_repo, "commit", "--allow-empty", "-m", "feat!: released already");
            GitTestRepository.RunGit(_repo, "tag", tag);
        }

        foreach (var message in messages)
        {
            GitTestRepository.RunGit(_repo, "commit", "--allow-empty", "-m", message);
        }

        var variables = await RunAsync(new GitVersionTask { Directory = "repo", Increment = "Conventional" });

        Assert.Equal(expected, variables["build_version"]);
    }

    [Fact]
    public async Task ExecuteAsync_CountsOnlyTheProjectsCommits_WithPaths()
    {
        CommitFile("src/Api/a.cs", "feat: the api");
        GitTestRepository.RunGit(_repo, "tag", "api/v1.4.0");
        GitTestRepository.RunGit(_repo, "tag", "web/v3.0.0");
        CommitFile("apps/web/é b.ts", "feat!: the web");
        CommitFile("src/Api/README.md", "docs: the api");

        GitVersionTask Api() => new() { Directory = "repo", TagPrefix = "api/v", Increment = "conventional", Paths = ["repo/src/Api/**", "!**/*.md"] };
        var api = await RunAsync(Api());
        var web = await RunAsync(new GitVersionTask { Directory = "repo", TagPrefix = "web/v", Increment = "conventional", Paths = ["repo/apps/web/é*.{js,ts}"] });

        Assert.Equal("1.4.0", api["build_version"]);
        Assert.Equal("0", api["build_height"]);
        Assert.Equal("api/v1.4.0", api["build_tag"]);
        Assert.Equal("4.0.0-alpha.1", web["build_version"]);

        CommitFile("src/Api/a.cs", "fix: the api");
        Assert.Equal("1.4.1-alpha.1", (await RunAsync(Api()))["build_version"]);
    }

    [Fact]
    public async Task ExecuteAsync_CountsTheProjectsItReferences_WithProject()
    {
        CommitFile("src/Api/Api.csproj", """<Project><ItemGroup><ProjectReference Include="..\Shared\Shared.csproj" /></ItemGroup></Project>""");
        CommitFile("src/Shared/Shared.csproj", "<Project />");
        GitTestRepository.RunGit(_repo, "tag", "v1.0.0");
        CommitFile("src/Shared/a.cs", "fix: shared");
        CommitFile("src/Other/a.cs", "fix: other");
        GitTestRepository.RunGit(_repo, "mv", "src/Other/a.cs", "src/Api/a.cs");
        GitTestRepository.RunGit(_repo, "commit", "-m", "refactor: move into the api");
        GitTestRepository.RunGit(_repo, "mv", "src/Api/a.cs", "src/Other/a.cs");
        GitTestRepository.RunGit(_repo, "commit", "-m", "refactor: move out of the api");

        // From a subfolder, so git's paths, which start at the root, aren't relative to the working directory.
        var context = NewContext(new() { ["project"] = "Api/Api.csproj" }, Path.Combine(_repo, "src"));
        await new GitVersionTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("1.0.1-alpha.3", context.Workflow.Variables["build_version"]);
    }

    [Fact]
    public async Task ExecuteAsync_WithPaths_CountsAMergedBranchsCommits_NotTheMerge()
    {
        GitTestRepository.RunGit(_repo, "tag", "v1.0.0");
        GitTestRepository.RunGit(_repo, "checkout", "-q", "-b", "feature");
        CommitFile("src/a.cs", "feat: a");
        CommitFile("src/a.cs", "fix: a");
        GitTestRepository.RunGit(_repo, "checkout", "-q", "main");
        CommitFile("other.txt", "feat!: not the project's");
        GitTestRepository.RunGit(_repo, "merge", "-q", "--no-edit", "feature");

        var variables = await RunAsync(new GitVersionTask { Directory = "repo", Increment = "conventional", Paths = ["repo/src/**"] });

        Assert.Equal("1.1.0-alpha.2", variables["build_version"]);
    }

    [Fact]
    public async Task ExecuteAsync_WithPaths_CountsFromTheFirstCommit_WithoutATag()
    {
        Commit(2);

        Assert.Equal("0.0.1-alpha.1", (await RunAsync(new GitVersionTask { Directory = "repo", Paths = ["repo/file.txt"] }))["build_version"]);
        Assert.Equal("0.0.1-alpha.0", (await RunAsync(new GitVersionTask { Directory = "repo", Paths = ["repo/none/**"] }))["build_version"]);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsPathsAndProjectsItCantUse()
    {
        GitTestRepository.RunGit(_repo, "tag", "v1.0.0");

        Assert.Contains("../x", (await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync(new GitVersionTask { Directory = "repo", Paths = ["../x"] }))).Message);
        Assert.Contains("None.csproj", (await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync(new GitVersionTask { Directory = "repo", Projects = ["None.csproj"] }))).Message);
    }

    [Fact]
    public async Task ExecuteAsync_ContinuesAPrerelease()
    {
        GitTestRepository.RunGit(_repo, "tag", "v2.0.0-rc.1");
        Commit(2);

        var variables = await RunAsync(new GitVersionTask { Directory = "repo" });

        Assert.Equal("2.0.0-rc.1.2", variables["build_version"]);
        Assert.Equal("rc.1.2", variables["build_prerelease"]);
    }

    [Fact]
    public async Task ExecuteAsync_CountsEveryCommitWithoutATag()
    {
        Commit(2);

        var variables = await RunAsync(new GitVersionTask { Directory = "repo" });

        Assert.Equal("0.0.1-alpha.3", variables["build_version"]);
        Assert.Equal("", variables["build_tag"]);
        Assert.Equal("3", variables["build_height"]);
    }

    [Fact]
    public async Task ExecuteAsync_PrefersTheReleaseWhenACommitHasSeveralTags()
    {
        GitTestRepository.RunGit(_repo, "tag", "v1.0.0-rc.2");
        GitTestRepository.RunGit(_repo, "tag", "v1.0.0");
        GitTestRepository.RunGit(_repo, "tag", "v1.0.0-rc.10");

        var variables = await RunAsync(new GitVersionTask { Directory = "repo" });

        Assert.Equal("1.0.0", variables["build_version"]);
        Assert.Equal("v1.0.0", variables["build_tag"]);
    }

    [Fact]
    public async Task ExecuteAsync_UsesTheNearestTagAndIgnoresOtherPrefixes()
    {
        GitTestRepository.RunGit(_repo, "tag", "v1.0.0");
        Commit(1);
        GitTestRepository.RunGit(_repo, "tag", "v1.1.0");
        Commit(2);
        GitTestRepository.RunGit(_repo, "tag", "vscode-v0.9.0");
        Commit(1);

        var variables = await RunAsync(new GitVersionTask { Directory = "repo" });

        Assert.Equal("1.1.1-alpha.3", variables["build_version"]);
        Assert.Equal("v1.1.0", variables["build_tag"]);
    }

    [Fact]
    public async Task ExecuteAsync_TakesAnotherTagPrefixFromJsonStyleInputs()
    {
        GitTestRepository.RunGit(_repo, "tag", "v9.0.0");
        GitTestRepository.RunGit(_repo, "tag", "release-1.4");
        Commit(1);
        var context = NewContext(new() { ["directory"] = "repo", ["tagPrefix"] = "release-", ["variablePrefix"] = "app_" });

        await new GitVersionTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("1.4.1-alpha.1", context.Workflow.Variables["app_version"]);
        Assert.Equal("release-1.4", context.Workflow.Variables["app_tag"]);
    }

    [Fact]
    public async Task ExecuteAsync_AddsBuildMetadataToTheVersionOnly()
    {
        GitTestRepository.RunGit(_repo, "tag", "v1.2.0");
        Commit(1);

        var variables = await RunAsync(new GitVersionTask { Directory = "repo", BuildMetadata = "ci.42" });

        Assert.Equal("1.2.1-alpha.1+ci.42", variables["build_version"]);
        Assert.Equal("1.2.1", variables["build_version_core"]);
    }

    [Fact]
    public async Task ExecuteAsync_DropsATagsOwnBuildMetadata()
    {
        GitTestRepository.RunGit(_repo, "tag", "v1.2.0+old");

        var variables = await RunAsync(new GitVersionTask { Directory = "repo" });

        Assert.Equal("1.2.0", variables["build_version"]);
    }

    [Fact]
    public async Task ExecuteAsync_FailsForANearestTagThatIsNotAVersion()
    {
        GitTestRepository.RunGit(_repo, "tag", "v1-beta");
        Commit(1);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync(new GitVersionTask { Directory = "repo" }));

        Assert.Contains("'v1-beta'", ex.Message);
    }

    [Theory]
    [InlineData("alpha_1", null, null, "prereleaseLabel")]
    [InlineData(null, "a+b", null, "buildMetadata")]
    [InlineData(null, null, "huge", "increment")]
    public async Task ExecuteAsync_RejectsBadInputs(string? label, string? metadata, string? increment, string input)
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            RunAsync(new GitVersionTask { Directory = "repo", PrereleaseLabel = label, BuildMetadata = metadata, Increment = increment }));

        Assert.Contains($"'{input}'", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_RefusesAShallowCloneUnlessAllowed()
    {
        GitTestRepository.RunGit(_repo, "tag", "v1.0.0");
        Commit(3);
        GitTestRepository.RunGit(_root, "clone", "--depth", "1", new Uri(_repo).AbsoluteUri, "shallow");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync(new GitVersionTask { Directory = "shallow" }));
        var variables = await RunAsync(new GitVersionTask { Directory = "shallow", AllowShallow = true });

        Assert.Contains("fetch-depth: 0", ex.Message);
        Assert.Equal("0.0.1-alpha.1", variables["build_version"]);   // why it's refused: the history isn't there
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotOverwriteAVariableGivenOnTheCommandLine()
    {
        GitTestRepository.RunGit(_repo, "tag", "v1.2.0");
        var context = new StepContext
        {
            Workflow = new WorkflowContext
            {
                WorkingDirectory = _root,
                Logger = NullLogger.Instance,
                VariableOverrides = new Dictionary<string, string> { ["build_version"] = "9.9.9-local" },
            },
            DisplayName = "git-version",
            Inputs = new Dictionary<string, string>(),
        };
        context.Workflow.Variables["build_version"] = "9.9.9-local";

        await new GitVersionTask { Directory = "repo" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("9.9.9-local", context.Workflow.Variables["build_version"]);
        Assert.Equal("1.2.0", context.Workflow.Variables["build_version_core"]);
    }

    [Fact]
    public void VariablesSet_AreTheFiveVariables_WithThePrefix()
    {
        string[] names = ["version", "version_core", "prerelease", "height", "tag"];

        Assert.Equal(names.Select(name => "build_" + name), new GitVersionTask().VariablesSet(new Dictionary<string, string>()));
        Assert.Equal(names.Select(name => "x_" + name), new GitVersionTask { VariablePrefix = "x_" }.VariablesSet(new Dictionary<string, string>()));
    }

    [Theory]
    [InlineData("1.0.0", "1.0.0-rc.1", 1)]
    [InlineData("1.0.0-rc.10", "1.0.0-rc.2", 1)]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1", -1)]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta", -1)]
    [InlineData("1.0.0-beta", "1.0.0-alpha.beta", 1)]
    [InlineData("1.10.0", "1.9.0", 1)]
    [InlineData("1.2", "1.2.0", 0)]
    public void SemVersion_OrdersBySemVerPrecedence(string left, string right, int expected)
    {
        Assert.Equal(expected, Math.Sign(SemVersion.Parse(left)!.CompareTo(SemVersion.Parse(right))));
    }

    private void Commit(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _commits++;
            File.WriteAllText(Path.Combine(_repo, $"file{_commits}.txt"), $"commit {_commits}");
            GitTestRepository.RunGit(_repo, "add", ".");
            GitTestRepository.RunGit(_repo, "commit", "-m", $"commit {_commits}");
        }
    }

    // The message is the content too, so a second commit to a file changes it.
    private void CommitFile(string file, string contentAndMessage)
    {
        var path = Path.Combine(_repo, file);
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contentAndMessage);
        GitTestRepository.RunGit(_repo, "add", ".");
        GitTestRepository.RunGit(_repo, "commit", "-m", contentAndMessage);
    }

    private async Task<IDictionary<string, string>> RunAsync(GitVersionTask task)
    {
        var context = NewContext();
        await task.ExecuteAsync(context, CancellationToken.None);
        return context.Workflow.Variables;
    }

    private StepContext NewContext(Dictionary<string, string>? inputs = null, string? workingDirectory = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = workingDirectory ?? _root, Logger = NullLogger.Instance },
        DisplayName = "git-version",
        Inputs = inputs ?? new Dictionary<string, string>(),
    };
}
