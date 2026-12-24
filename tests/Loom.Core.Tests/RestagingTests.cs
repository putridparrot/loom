using Loom.Testing;

namespace Loom.Core.Tests;

/// <summary>A partly staged file that another program is using while a hook with <c>restage</c> runs.</summary>
public sealed class RestagingTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("loom-restaging-").FullName;
    private readonly string _file;

    public RestagingTests()
    {
        _file = Path.Combine(_directory, "a.js");
        File.WriteAllText(_file, "partly staged");
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task AFileThatCannotBeRead_IsAClearError_BeforeTheTargetsRun()
    {
        // Elsewhere, locks don't stop a program that doesn't ask; permissions do, but not for root.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var locked = new FileStream(_file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var error = await Assert.ThrowsAsync<LoomException>(StartAsync);

        Assert.StartsWith("Couldn't read a.js, which has changes you haven't staged", error.Message);
        Assert.Contains("Close any program that has it open, then commit again.", error.Message);
    }

    [Fact]
    public async Task AFileThatAnotherProgramHasOpen_ButShares_IsFine()
    {
        using var open = new FileStream(_file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        var restaging = await StartAsync();

        Assert.Empty(await restaging.FinishAsync(CancellationToken.None, new FakeProcessRunner()));
    }

    [Fact]
    public async Task AFileThatIsDeletedWhileTheTargetsRun_CountsAsChanged()
    {
        var restaging = await StartAsync();
        File.Delete(_file);

        var error = await Assert.ThrowsAsync<LoomException>(() => restaging.FinishAsync(CancellationToken.None, new FakeProcessRunner()));

        Assert.Contains("The hook's targets changed a.js", error.Message);
    }

    private Task<Restaging> StartAsync() => Restaging.StartAsync(
        GitHooks.Git("pre-commit", _directory, new FakeProcessRunner().RespondWhenArgument("diff", output: "a.js"), CancellationToken.None), _directory, ["a.js"]);
}
