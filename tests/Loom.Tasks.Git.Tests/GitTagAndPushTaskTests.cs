using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Git.Tests;

public class GitTagAndPushTaskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-git-tag-tests-").FullName;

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
    public void GitTag_BuildsALightweightTag() =>
        Assert.Equal(["tag", "v1.0.0"], new GitTagTask().BuildArguments(NewContext(new() { ["tag"] = "v1.0.0" })));

    [Fact]
    public void GitTag_BuildsAnAnnotatedForcedTagOnACommit()
    {
        var context = NewContext();
        context.Workflow.Variables["version"] = "1.0.0";

        var arguments = new GitTagTask { Tag = "v$(version)", Message = "Release $(version)", Commit = "abc123", Force = true }.BuildArguments(context);

        Assert.Equal(["tag", "--annotate", "--message", "Release 1.0.0", "--force", "v1.0.0", "abc123"], arguments);
    }

    [Fact]
    public void GitTag_RequiresATag() =>
        Assert.Contains("tag", Assert.Throws<LoomTaskException>(() => new GitTagTask().BuildArguments(NewContext())).Message);

    [Fact]
    public void GitPush_DefaultsToOrigin() =>
        Assert.Equal(["push", "origin"], new GitPushTask().BuildArguments(NewContext()));

    [Fact]
    public void GitPush_BuildsEveryOption()
    {
        var arguments = new GitPushTask { Remote = "upstream", Refs = ["main", "v1.0.0"], Tags = true, ForceWithLease = true }.BuildArguments(NewContext());

        Assert.Equal(["push", "--tags", "--force-with-lease", "upstream", "main", "v1.0.0"], arguments);
    }

    [Fact]
    public void GitPush_TakesRefsAsAListInput()
    {
        var context = new StepContext
        {
            Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance },
            DisplayName = "git-push",
            Inputs = new Dictionary<string, string>(),
            ListInputs = new Dictionary<string, IReadOnlyList<string>> { ["ref"] = ["main", "v2"] },
        };

        Assert.Equal(["push", "origin", "main", "v2"], new GitPushTask().BuildArguments(context));
    }

    [Fact]
    public async Task TagThenPush_ReachesTheRemote()
    {
        var remote = Path.Combine(_root, "remote.git");
        Directory.CreateDirectory(remote);
        GitTestRepository.RunGit(remote, "init", "--bare");

        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);
        GitTestRepository.RunGit(repo, "remote", "add", "origin", remote);

        await new GitTagTask { Directory = "repo", Tag = "v1.0.0", Message = "Release 1.0.0" }.ExecuteAsync(NewContext(), CancellationToken.None);
        await new GitPushTask { Directory = "repo", Refs = ["main", "v1.0.0"] }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal(GitTestRepository.Output(repo, "rev-parse", "HEAD"), GitTestRepository.Output(remote, "rev-parse", "main"));
        Assert.Equal("tag", GitTestRepository.Output(remote, "cat-file", "-t", "v1.0.0"));
    }

    [Fact]
    public async Task GitTag_FailsWhenTheTagExists()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);
        GitTestRepository.RunGit(repo, "tag", "v1.0.0");

        await Assert.ThrowsAsync<LoomTaskException>(() =>
            new GitTagTask { Directory = "repo", Tag = "v1.0.0" }.ExecuteAsync(NewContext(), CancellationToken.None));
    }

    private StepContext NewContext(Dictionary<string, string>? inputs = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance },
        DisplayName = "git",
        Inputs = inputs ?? [],
    };
}
