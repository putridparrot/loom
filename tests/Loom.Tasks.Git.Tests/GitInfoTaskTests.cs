using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Git.Tests;

public class GitInfoTaskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-git-info-tests-").FullName;

    [Fact]
    public void VariablesSet_AreTheSixVariables_WithThePrefix()
    {
        string[] names = ["commit", "short_commit", "branch", "tag", "version", "dirty"];

        Assert.Equal(names.Select(name => "git_" + name), new GitInfoTask().VariablesSet(new Dictionary<string, string>()));
        Assert.Equal(names.Select(name => "repo_" + name), new GitInfoTask { VariablePrefix = "repo_" }.VariablesSet(new Dictionary<string, string>()));
        Assert.Equal(names.Select(name => "src_" + name), new GitInfoTask().VariablesSet(new Dictionary<string, string> { ["variablePrefix"] = "src_" }));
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
    public async Task ExecuteAsync_DescribesACleanUntaggedCommit()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);
        var context = NewContext();

        await new GitInfoTask { Directory = "repo" }.ExecuteAsync(context, CancellationToken.None);

        var variables = context.Workflow.Variables;
        Assert.Equal(GitTestRepository.Output(repo, "rev-parse", "HEAD"), variables["git_commit"]);
        Assert.StartsWith(variables["git_short_commit"], variables["git_commit"], StringComparison.Ordinal);
        Assert.Equal("main", variables["git_branch"]);
        Assert.Equal("", variables["git_tag"]);
        Assert.Equal("", variables["git_version"]);
        Assert.Equal("false", variables["git_dirty"]);
    }

    [Fact]
    public async Task ExecuteAsync_TakesTheVersionFromAReleaseTag()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);
        GitTestRepository.RunGit(repo, "tag", "some-other-tag");
        GitTestRepository.RunGit(repo, "tag", "v1.2.3");
        var context = NewContext();

        await new GitInfoTask { Directory = "repo" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("v1.2.3", context.Workflow.Variables["git_tag"]);
        Assert.Equal("1.2.3", context.Workflow.Variables["git_version"]);
    }

    [Fact]
    public async Task ExecuteAsync_IgnoresTagsWhereNoDigitFollowsThePrefix()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);
        GitTestRepository.RunGit(repo, "tag", "vscode-v0.1.0");
        var context = NewContext();

        await new GitInfoTask { Directory = "repo" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("vscode-v0.1.0", context.Workflow.Variables["git_tag"]);
        Assert.Equal("", context.Workflow.Variables["git_version"]);
    }

    [Fact]
    public async Task ExecuteAsync_PrefersAReleaseTagToAnotherTagStartingWithThePrefix()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);
        GitTestRepository.RunGit(repo, "tag", "vscode-v0.1.0");
        GitTestRepository.RunGit(repo, "tag", "v0.3.0");
        var context = NewContext();

        await new GitInfoTask { Directory = "repo" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("v0.3.0", context.Workflow.Variables["git_tag"]);
        Assert.Equal("0.3.0", context.Workflow.Variables["git_version"]);
    }

    [Fact]
    public async Task ExecuteAsync_PrefersTheHighestVersionTag()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);
        GitTestRepository.RunGit(repo, "tag", "v1.9.0");
        GitTestRepository.RunGit(repo, "tag", "v1.10.0");
        var context = NewContext();

        await new GitInfoTask { Directory = "repo" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("1.10.0", context.Workflow.Variables["git_version"]);
    }

    [Fact]
    public async Task ExecuteAsync_UsesACustomTagPrefixAndVariablePrefix()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);
        GitTestRepository.RunGit(repo, "tag", "release-4.0");
        var context = NewContext(new() { ["directory"] = "repo", ["tagPrefix"] = "release-", ["variablePrefix"] = "src_" });

        await new GitInfoTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("4.0", context.Workflow.Variables["src_version"]);
        Assert.False(context.Workflow.Variables.ContainsKey("git_version"));
    }

    [Fact]
    public async Task ExecuteAsync_TreatsAnyTagAsAVersionWithAnEmptyPrefix()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);
        GitTestRepository.RunGit(repo, "tag", "2.0.0");
        var context = NewContext(new() { ["directory"] = "repo", ["tagPrefix"] = "" });

        await new GitInfoTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("2.0.0", context.Workflow.Variables["git_version"]);
    }

    [Fact]
    public async Task ExecuteAsync_ReportsUncommittedChanges()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);
        await File.WriteAllTextAsync(Path.Combine(repo, "new.txt"), "untracked");
        var context = NewContext();

        await new GitInfoTask { Directory = "repo" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("true", context.Workflow.Variables["git_dirty"]);
    }

    [Fact]
    public async Task ExecuteAsync_LeavesADetachedHeadWithoutABranch()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);
        GitTestRepository.RunGit(repo, "checkout", "--detach");
        var context = NewContext();

        await new GitInfoTask { Directory = "repo" }.ExecuteAsync(context, CancellationToken.None);

        // CiEnvironmentReset clears the CI variables a branch could otherwise come from.
        Assert.Equal("", context.Workflow.Variables["git_branch"]);
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotOverwriteAVariableSetOnTheCommandLine()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);
        GitTestRepository.RunGit(repo, "tag", "v1.0.0");
        var context = NewContext(overrides: new() { ["git_version"] = "9.9.9-local" });
        context.Workflow.Variables["git_version"] = "9.9.9-local";

        await new GitInfoTask { Directory = "repo" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("9.9.9-local", context.Workflow.Variables["git_version"]);
        Assert.Equal("v1.0.0", context.Workflow.Variables["git_tag"]);
    }

    [Fact]
    public async Task ExecuteAsync_FailsOutsideARepository()
    {
        Directory.CreateDirectory(Path.Combine(_root, "plain"));

        await Assert.ThrowsAsync<LoomTaskException>(() =>
            new GitInfoTask { Directory = "plain" }.ExecuteAsync(NewContext(), CancellationToken.None));
    }

    private StepContext NewContext(Dictionary<string, string>? inputs = null, Dictionary<string, string>? overrides = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance, VariableOverrides = overrides ?? [] },
        DisplayName = "git-info",
        Inputs = inputs ?? [],
    };
}
