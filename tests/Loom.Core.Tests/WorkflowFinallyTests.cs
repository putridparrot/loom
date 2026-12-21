namespace Loom.Core.Tests;

public class WorkflowFinallyTests
{
    [Fact]
    public async Task TargetFinally_RunsAfterTheStepsSucceed()
    {
        var order = new List<string>();
        var workflow = new Workflow("test").Target("build", t => t
            .Step("compile", _ => order.Add("compile"))
            .Finally(f => f.Step("cleanup", _ => order.Add("cleanup"))));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
        Assert.Equal(["compile", "cleanup"], order);
    }

    [Fact]
    public async Task TargetFinally_RunsAfterAStepFails_AndTheRunStillFails()
    {
        var order = new List<string>();
        var workflow = new Workflow("test").Target("test", t => t
            .Step("start database", _ => order.Add("start"))
            .Step("integration tests", _ => throw new LoomTaskException("tests failed"))
            .Step("never", _ => order.Add("never"))
            .Finally(f => f.Step("stop database", _ => order.Add("stop"))));

        Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
        Assert.Equal(["start", "stop"], order);
    }

    [Fact]
    public async Task TargetFinally_RunsEveryStepEvenIfOneFails()
    {
        var order = new List<string>();
        var logger = new CapturingLogger();
        var workflow = new Workflow("test").Target("build", t => t
            .Step("compile", _ => { })
            .Finally(f => f
                .Step("first", _ => throw new LoomTaskException("first broke"))
                .Step("second", _ => order.Add("second"))));

        Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse([]), logger));
        Assert.Equal(["second"], order);
        Assert.Contains(logger.Messages, m => m.Contains("first broke"));
    }

    [Fact]
    public async Task TargetFinally_RunsAfterCancellation()
    {
        using var cts = new CancellationTokenSource();
        var cleanedUp = false;
        var workflow = new Workflow("test").Target("build", t => t
            .Step("slow", async (_, ct) =>
            {
                cts.Cancel();
                await Task.Delay(Timeout.Infinite, ct);
            })
            .Finally(f => f.Step("cleanup", (_, ct) =>
            {
                // The run's cancellation doesn't reach finally steps.
                Assert.False(ct.IsCancellationRequested);
                cleanedUp = true;
                return Task.CompletedTask;
            })));

        Assert.Equal(130, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger(), cts.Token));
        Assert.True(cleanedUp);
    }

    [Fact]
    public async Task TargetFinally_DoesNotRunWhenNoStepStarted()
    {
        var cleanedUp = false;
        var workflow = new Workflow("test")
            .Target("broken", t => t.Step("fail", _ => throw new LoomTaskException("broken")))
            .Target("build", t => t
                .DependsOn("broken")
                .Step("compile", _ => { })
                .Finally(f => f.Step("cleanup", _ => cleanedUp = true)));

        Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
        Assert.False(cleanedUp);
    }

    [Fact]
    public async Task TargetFinally_IsNotFilteredByStep()
    {
        var order = new List<string>();
        var workflow = new Workflow("test").Target("build", t => t
            .Step("compile", _ => order.Add("compile"))
            .Step("lint", _ => order.Add("lint"))
            .Finally(f => f.Step("cleanup", _ => order.Add("cleanup"))));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse(["--step", "lint"]), new CapturingLogger()));
        Assert.Equal(["lint", "cleanup"], order);
    }

    [Fact]
    public async Task TargetFinally_RunsForAParallelTarget()
    {
        var order = new List<string>();
        var workflow = new Workflow("test").Target("build", t => t
            .Parallel()
            .Step("a", _ => { lock (order) { order.Add("a"); } })
            .Step("b", _ => { lock (order) { order.Add("b"); } })
            .Finally(f => f.Step("cleanup", _ => { lock (order) { order.Add("cleanup"); } })));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
        Assert.Equal("cleanup", order[^1]);
        Assert.Equal(3, order.Count);
    }

    [Fact]
    public async Task TargetFinally_FailureFailsTheTargetAndSkipsDependents()
    {
        var deployed = false;
        var workflow = new Workflow("test")
            .Target("build", t => t
                .Step("compile", _ => { })
                .Finally(f => f.Step("cleanup", _ => throw new LoomTaskException("cleanup failed"))))
            .Target("deploy", t => t.DependsOn("build").Step("deploy", _ => deployed = true))
            .DefaultTarget("deploy");

        Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse(["--continue-on-error"]), new CapturingLogger()));
        Assert.False(deployed);
    }

    [Fact]
    public async Task WorkflowFinally_RunsAfterSuccess()
    {
        var order = new List<string>();
        var workflow = new Workflow("test")
            .Step("build", _ => order.Add("build"))
            .Finally(f => f.Step("cleanup", _ => order.Add("cleanup")));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
        Assert.Equal(["build", "cleanup"], order);
    }

    [Fact]
    public async Task WorkflowFinally_RunsAfterAFailureAndAfterSkippedTargets()
    {
        var order = new List<string>();
        var workflow = new Workflow("test")
            .Target("build", t => t.Step("compile", _ => throw new LoomTaskException("broken")))
            .Target("deploy", t => t.DependsOn("build").Step("deploy", _ => order.Add("deploy")))
            .DefaultTarget("deploy")
            .Finally(f => f
                .Step("first", _ => throw new LoomTaskException("also broken"))
                .Step("second", _ => order.Add("second")));

        var logger = new CapturingLogger();
        Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse([]), logger));
        Assert.Equal(["second"], order);
        Assert.Contains(logger.Messages, m => m.Contains("[(finally)] first: also broken"));
    }

    [Fact]
    public async Task WorkflowFinally_RunsAfterCancellationAndKeepsTheCancelledExitCode()
    {
        var cleanedUp = false;
        var workflow = new Workflow("test")
            .Step("build", _ => { })
            .Finally(f => f.Step("cleanup", _ => cleanedUp = true));

        Assert.Equal(130, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger(), new CancellationToken(canceled: true)));
        Assert.True(cleanedUp);
    }

    [Fact]
    public async Task WorkflowFinally_FailureFailsAnOtherwiseSuccessfulRun()
    {
        var workflow = new Workflow("test")
            .Step("build", _ => { })
            .Finally(f => f.Step("cleanup", _ => throw new LoomTaskException("cleanup failed")));

        Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
    }

    [Fact]
    public async Task WorkflowFinally_DoesNotRunWhenTheRunNeverStarts()
    {
        var cleanedUp = false;
        var workflow = new Workflow("test")
            .Step("build", _ => { })
            .Finally(f => f.Step("cleanup", _ => cleanedUp = true));

        await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse(["--target", "nope"]), new CapturingLogger())));
        Assert.False(cleanedUp);
    }

    [Fact]
    public async Task FinallySteps_RetryAndTimeOutLikeOtherSteps()
    {
        var attempts = 0;
        var workflow = new Workflow("test")
            .Step("build", _ => { })
            .Finally(f => f.Step("flaky cleanup", _ =>
            {
                if (++attempts < 2)
                {
                    throw new LoomTaskException("not yet");
                }
            }, retries: 1));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
        Assert.Equal(2, attempts);
    }

    [Theory]
    [InlineData("DependsOn")]
    [InlineData("When")]
    [InlineData("Parallel")]
    [InlineData("Finally")]
    [InlineData("Description")]
    public void Finally_OnlyAcceptsSteps(string method)
    {
        Action<TargetBuilder> configure = method switch
        {
            "DependsOn" => f => f.DependsOn("x"),
            "When" => f => f.When(_ => true),
            "Parallel" => f => f.Parallel(),
            "Finally" => f => f.Finally(_ => { }),
            _ => f => f.Description("x"),
        };

        var error = Assert.Throws<InvalidOperationException>(() => new Workflow("test").Target("t", t => t.Finally(configure)));
        Assert.Contains($"{method}(...) can't be used inside Finally", error.Message);
        Assert.Throws<InvalidOperationException>(() => new Workflow("test").Finally(configure));
    }

    [Fact]
    public async Task DryRun_ShowsFinallySteps()
    {
        var workflow = new Workflow("test")
            .Target("build", t => t.Step("compile", _ => { }).Finally(f => f.Step("stop database", _ => { })))
            .Finally(f => f.Step("remove temp files", _ => { }));

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(["--dry-run"])));

        Assert.Contains("[build] (finally) stop database", output);
        Assert.Contains("Finally (always runs):", output);
        Assert.Contains("  remove temp files", output);
    }
}
