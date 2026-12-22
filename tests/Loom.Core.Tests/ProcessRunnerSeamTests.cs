using System.Text;
using Loom.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Core.Tests;

public class ProcessRunnerSeamTests
{
    [Fact]
    public void AWorkflowContext_StartsRealProcessesByDefault() =>
        Assert.Same(SystemProcessRunner.Instance, NewContext().Workflow.Processes);

    [Fact]
    public async Task RunCheckedAsync_GoesThroughTheContextsRunner()
    {
        var processes = new FakeProcessRunner();
        var context = NewContext(processes);

        var exitCode = await ProcessRunner.RunCheckedAsync(context, "tool run", "tool", ["run", "--fast"], null, CancellationToken.None);

        Assert.Equal(0, exitCode);
        var request = processes.Single;
        Assert.Equal("tool", request.FileName);
        Assert.Equal(["run", "--fast"], request.Arguments);
        Assert.Equal(context.Workflow.WorkingDirectory, request.WorkingDirectory);
    }

    [Fact]
    public async Task RunCheckedAsync_UsesTheWorkingDirectoryItIsGiven()
    {
        var processes = new FakeProcessRunner();
        var elsewhere = Path.Combine(Path.GetTempPath(), "elsewhere");

        await ProcessRunner.RunCheckedAsync(NewContext(processes), "tool", "tool", [], null, CancellationToken.None, elsewhere);

        Assert.Equal(elsewhere, processes.Single.WorkingDirectory);
    }

    [Fact]
    public async Task RunCheckedAsync_FailsTheStepOnAnExitCodeThatIsNotASuccess()
    {
        var processes = new FakeProcessRunner().RespondToAll(exitCode: 4);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            ProcessRunner.RunCheckedAsync(NewContext(processes), "tool run", "tool", [], null, CancellationToken.None));

        Assert.Equal("Step 'step': 'tool run' exited with code 4.", ex.Message);
    }

    [Fact]
    public async Task RunCheckedAsync_AcceptsTheSuccessExitCodesItIsGiven()
    {
        var processes = new FakeProcessRunner().RespondToAll(exitCode: 1);

        var exitCode = await ProcessRunner.RunCheckedAsync(
            NewContext(processes), "tool", "tool", [], new ProcessRunOptions { SuccessExitCodes = [0, 1] }, CancellationToken.None);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task RunAsync_WithAContext_ReturnsTheExitCodeUnchecked()
    {
        var processes = new FakeProcessRunner().RespondToAll(exitCode: 2);

        Assert.Equal(2, await ProcessRunner.RunAsync(NewContext(processes), "tool", [], null, CancellationToken.None));
    }

    [Fact]
    public async Task TheFake_CapturesScriptedOutputAsTheOptionsSay()
    {
        var processes = new FakeProcessRunner().RespondToAll(output: "one\ntwo", error: "warning");
        var output = new StringBuilder();
        var error = new StringBuilder();

        await ProcessRunner.RunCheckedAsync(
            NewContext(processes), "tool", "tool", [], new ProcessRunOptions { CapturedOutput = output, CapturedError = error }, CancellationToken.None);

        Assert.Equal(["one", "two"], output.ToString().ReplaceLineEndings("\n").TrimEnd().Split('\n'));
        Assert.Equal("warning", error.ToString().Trim());
    }

    [Fact]
    public async Task WithProcessRunner_ReachesEveryStepOfARun()
    {
        var processes = new FakeProcessRunner();
        var workflow = new Workflow("Seam")
            .WithProcessRunner(processes)
            .Target("build", t => t.Step("Compile", (context, ct) => ProcessRunner.RunCheckedAsync(context, "compile", "compiler", ["a.src"], null, ct)))
            .Target("ship", t => t.DependsOn("build").Step("Upload", (context, ct) => ProcessRunner.RunCheckedAsync(context, "upload", "uploader", ["a.out"], null, ct)))
            .DefaultTarget("ship");

        await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync([])));

        Assert.Equal(["compiler a.src", "uploader a.out"], processes.CommandLines);
    }

    [Fact]
    public async Task WithProcessRunner_AFailingCommandFailsTheRun()
    {
        var processes = new FakeProcessRunner().RespondToAll(exitCode: 1);
        var workflow = new Workflow("Seam")
            .WithProcessRunner(processes)
            .Step("Compile", (context, ct) => ProcessRunner.RunCheckedAsync(context, "compile", "compiler", [], null, ct));

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(1, await workflow.RunAsync([])));

        Assert.Contains("'compile' exited with code 1", output);
    }

    [Fact]
    public async Task TheSystemRunner_StartsARealProcess()
    {
        var output = new StringBuilder();

        var exitCode = await SystemProcessRunner.Instance.RunAsync(
            new ProcessRequest("dotnet", ["--version"], Directory.GetCurrentDirectory(), new ProcessRunOptions { CapturedOutput = output }),
            NullLogger.Instance,
            CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Matches(@"^\d+\.\d+", output.ToString().Trim());
    }

    private static StepContext NewContext(FakeProcessRunner? processes = null) => new()
    {
        Workflow = processes is null
            ? new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance }
            : new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance, Processes = processes },
        DisplayName = "step",
        Inputs = new Dictionary<string, string>(),
    };
}
