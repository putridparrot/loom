using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Git.Tests;

public class GitCheckoutTaskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-git-checkout-tests-").FullName;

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
    public async Task ExecuteAsync_ChecksOutAnExistingBranch()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo, "file.txt", "main content");
        GitTestRepository.CreateBranch(repo, "feature", "file.txt", "feature content");

        var task = new GitCheckoutTask();
        var context = NewStepContext("repo", new Dictionary<string, string> { ["ref"] = "feature" });

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("feature content", await File.ReadAllTextAsync(Path.Combine(repo, "file.txt")));
    }

    [Fact]
    public async Task ExecuteAsync_TakesItsOptionsAsProperties()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);

        var task = new GitCheckoutTask { Directory = "repo", Ref = "from-properties", CreateBranch = true };
        await task.ExecuteAsync(NewStepContext(null, new Dictionary<string, string>()), CancellationToken.None);

        Assert.Equal("from-properties", GetCurrentBranch(repo));
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsForAnUnknownInput()
    {
        var context = NewStepContext("repo", new Dictionary<string, string> { ["ref"] = "main", ["create"] = "true" });

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => new GitCheckoutTask().ExecuteAsync(context, CancellationToken.None));

        Assert.Contains("create", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_CreatesANewBranchWhenRequested()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);

        var task = new GitCheckoutTask();
        var context = NewStepContext("repo", new Dictionary<string, string> { ["ref"] = "brand-new", ["createBranch"] = "true" });

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("brand-new", GetCurrentBranch(repo));
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsForAnUnknownRef()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);

        var task = new GitCheckoutTask();
        var context = NewStepContext("repo", new Dictionary<string, string> { ["ref"] = "does-not-exist" });

        await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenRefInputIsMissing()
    {
        var repo = Path.Combine(_root, "repo");
        GitTestRepository.InitWithOneCommit(repo);

        var task = new GitCheckoutTask();
        var context = NewStepContext("repo", new Dictionary<string, string>());

        await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(context, CancellationToken.None));
    }

    private static string GetCurrentBranch(string repositoryDirectory)
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = repositoryDirectory,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("rev-parse");
        startInfo.ArgumentList.Add("--abbrev-ref");
        startInfo.ArgumentList.Add("HEAD");

        using var process = System.Diagnostics.Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();
        return output;
    }

    private StepContext NewStepContext(string? directory, IReadOnlyDictionary<string, string> inputs)
    {
        var allInputs = new Dictionary<string, string>(inputs, StringComparer.OrdinalIgnoreCase);
        if (directory is not null)
        {
            allInputs["directory"] = directory;
        }

        return new StepContext
        {
            Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance },
            DisplayName = "git-checkout",
            Inputs = allInputs,
        };
    }
}
