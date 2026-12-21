using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Git.Tests;

public class GitCloneTaskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-git-clone-tests-").FullName;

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
    public async Task ExecuteAsync_ClonesALocalRepository()
    {
        var source = Path.Combine(_root, "source");
        GitTestRepository.InitWithOneCommit(source, "file.txt", "hello");

        var task = new GitCloneTask();
        var context = NewStepContext(new Dictionary<string, string>
        {
            ["repository"] = source,
            ["destination"] = "cloned",
        });

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(_root, "cloned", "file.txt")));
    }

    [Fact]
    public async Task ExecuteAsync_ClonesASpecificBranch()
    {
        var source = Path.Combine(_root, "source");
        GitTestRepository.InitWithOneCommit(source, "file.txt", "main content");
        GitTestRepository.CreateBranch(source, "feature", "file.txt", "feature content");

        var task = new GitCloneTask();
        var context = NewStepContext(new Dictionary<string, string>
        {
            ["repository"] = source,
            ["destination"] = "cloned",
            ["branch"] = "feature",
        });

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("feature content", await File.ReadAllTextAsync(Path.Combine(_root, "cloned", "file.txt")));
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenTheRepositoryDoesNotExist()
    {
        var task = new GitCloneTask();
        var context = NewStepContext(new Dictionary<string, string>
        {
            ["repository"] = Path.Combine(_root, "does-not-exist"),
            ["destination"] = "cloned",
        });

        await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenRepositoryInputIsMissing()
    {
        var task = new GitCloneTask();
        var context = NewStepContext(new Dictionary<string, string>());

        await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public void BuildArguments_PropertiesGiveTheSameArgumentsAsInputs()
    {
        var fromInputs = new GitCloneTask().BuildArguments(NewStepContext(new Dictionary<string, string>
        {
            ["repository"] = "https://example.com/r.git",
            ["destination"] = "dest",
            ["branch"] = "main",
            ["depth"] = "1",
            ["submodules"] = "true",
        }));
        var fromProperties = new GitCloneTask
        {
            Repository = "https://example.com/r.git",
            Destination = "dest",
            Branch = "main",
            Depth = 1,
            Submodules = true,
        }.BuildArguments(NewStepContext(new Dictionary<string, string>()));

        Assert.Equal(["clone", "--branch", "main", "--depth", "1", "--recurse-submodules", "https://example.com/r.git", "dest"], fromInputs);
        Assert.Equal(fromInputs, fromProperties);
    }

    [Theory]
    [InlineData("depth", "0", "at least 1")]
    [InlineData("depth", "one", "whole number")]
    [InlineData("dept", "1", "unknown input(s): dept")]
    public void BuildArguments_RejectsABadInput(string name, string value, string expected) =>
        Assert.Contains(expected, Assert.Throws<LoomTaskException>(() => new GitCloneTask().BuildArguments(
            NewStepContext(new Dictionary<string, string> { ["repository"] = "r", [name] = value }))).Message);

    private StepContext NewStepContext(IReadOnlyDictionary<string, string> inputs) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance },
        DisplayName = "git-clone",
        Inputs = inputs,
    };
}
