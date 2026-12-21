namespace Loom.Core.Tests;

/// <summary>A <c>*.loom.json</c> project run through <see cref="Workflow.FromProject"/>.</summary>
public class WorkflowRunnerTests
{
    [Fact]
    public async Task RunAsync_ExpandsVariablesFromProjectDefaults()
    {
        var task = new RecordingTask("greet");
        var project = new LoomProject
        {
            Variables = new Dictionary<string, string> { ["environment"] = "dev" },
            Steps = [new TaskStep { Task = "greet", Inputs = new Dictionary<string, string> { ["target"] = "$(environment)" } }],
        };

        Assert.Equal(0, await RunAsync(project, [task]));

        Assert.Equal("dev", task.Invocations.Single().Inputs["target"]);
    }

    [Fact]
    public async Task RunAsync_OverrideWinsOverProjectDefault()
    {
        var task = new RecordingTask("greet");
        var project = new LoomProject
        {
            Variables = new Dictionary<string, string> { ["environment"] = "dev" },
            Steps = [new TaskStep { Task = "greet", Inputs = new Dictionary<string, string> { ["target"] = "$(environment)" } }],
        };

        Assert.Equal(0, await RunAsync(project, [task], "--environment", "staging"));

        Assert.Equal("staging", task.Invocations.Single().Inputs["target"]);
    }

    [Fact]
    public async Task RunAsync_StepFiltersByTaskName()
    {
        var build = new RecordingTask("build");
        var test = new RecordingTask("test");
        var project = new LoomProject { Steps = [new TaskStep { Task = "build" }, new TaskStep { Task = "test" }] };

        Assert.Equal(0, await RunAsync(project, [build, test], "--step", "test"));

        Assert.Empty(build.Invocations);
        Assert.Single(test.Invocations);
    }

    [Fact]
    public async Task RunAsync_FailsWhenTheStepFilterMatchesNothing()
    {
        var project = new LoomProject { Steps = [new TaskStep { Task = "build" }] };

        var output = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(1, await RunAsync(project, [new RecordingTask("build")], "--step", "does-not-exist")));

        Assert.Contains("No step matches 'does-not-exist'", output);
    }

    [Fact]
    public void FromProject_ThrowsForAnUnknownTaskBeforeAnythingRuns()
    {
        var build = new RecordingTask("build");
        var project = new LoomProject { Steps = [new TaskStep { Task = "build" }, new TaskStep { Task = "deploy" }] };

        Assert.Contains("deploy", Assert.Throws<LoomException>(() => Workflow.FromProject(project, new TaskRegistry([build]))).Message);
        Assert.Empty(build.Invocations);
    }

    [Fact]
    public async Task RunAsync_RetriesAndSucceeds()
    {
        var task = new FlakyTask("build", failuresBeforeSuccess: 2);
        var project = new LoomProject { Steps = [new TaskStep { Task = "build", Retries = 2 }] };

        Assert.Equal(0, await RunAsync(project, [task]));

        Assert.Equal(3, task.Attempts);
    }

    [Fact]
    public async Task RunAsync_FailsAfterExhaustingRetries()
    {
        var task = new FlakyTask("build", failuresBeforeSuccess: int.MaxValue);
        var project = new LoomProject { Steps = [new TaskStep { Task = "build", Retries = 2 }] };

        Assert.Equal(1, await RunAsync(project, [task]));
        Assert.Equal(3, task.Attempts);
    }

    [Fact]
    public async Task RunAsync_StepTimesOut()
    {
        var logger = new CapturingLogger();
        var project = new LoomProject { Steps = [new TaskStep { Task = "slow", TimeoutSeconds = 1 }] };

        Assert.Equal(1, await RunAsync(project, [new SlowTask("slow", TimeSpan.FromSeconds(30))], logger));
        Assert.Contains(logger.Messages, m => m.Contains("timed out"));
    }

    [Fact]
    public async Task RunAsync_DryRunPrintsThePlanWithoutInvokingTasks()
    {
        var task = new RecordingTask("build");
        var project = new LoomProject { Steps = [new TaskStep { Task = "build", DisplayName = "Build it", Retries = 2, TimeoutSeconds = 300 }] };

        var output = await ConsoleCapture.CaptureAsync(() => RunAsync(project, [task], "--dry-run"));

        Assert.Empty(task.Invocations);
        Assert.Contains("Build it", output);
        Assert.Contains("up to 2 retries", output);
        Assert.Contains("timeout", output);
    }

    [Fact]
    public async Task RunAsync_RedactsSecretsListedInTheProject()
    {
        var logger = new CapturingLogger();
        var project = new LoomProject
        {
            Variables = new Dictionary<string, string> { ["password"] = "hunter2" },
            Secrets = ["password"],
            Steps = [new TaskStep { Task = "noop", DisplayName = "Connecting with $(password)" }],
        };

        Assert.Equal(0, await RunAsync(project, [new RecordingTask("noop")], logger));

        Assert.DoesNotContain(logger.Messages, m => m.Contains("hunter2"));
        Assert.Contains(logger.Messages, m => m.Contains("***"));
    }

    [Fact]
    public async Task RunAsync_EmitsAdoLogIssueOnFailureWhenForced()
    {
        var project = new LoomProject { Steps = [new TaskStep { Task = "build", DisplayName = "Build it" }] };

        var output = await ConsoleCapture.CaptureAsync(() =>
            RunAsync(project, [new FlakyTask("build", failuresBeforeSuccess: int.MaxValue)], "--ado"));

        Assert.Contains("##vso[task.logissue type=error]Build it:", output);
    }

    [Fact]
    public async Task RunAsync_RunsTheDefaultTargetAndItsDependenciesOnce()
    {
        var order = new List<string>();
        var project = new LoomProject
        {
            Targets = new()
            {
                ["build"] = new LoomTarget { Steps = [Step("build")] },
                ["test"] = new LoomTarget { DependsOn = ["build"], Steps = [Step("test")] },
                ["pack"] = new LoomTarget { DependsOn = ["build"], Steps = [Step("pack")] },
                ["all"] = new LoomTarget { DependsOn = ["test", "pack"] },
                ["unrelated"] = new LoomTarget { Steps = [Step("unrelated")] },
            },
            DefaultTarget = "all",
        };

        Assert.Equal(0, await RunAsync(project, [Recording("step", order)]));

        Assert.Equal(3, order.Count);
        Assert.Equal("build", order[0]);
        Assert.Equal(["pack", "test"], order.Skip(1).Order());
    }

    [Fact]
    public async Task RunAsync_RunsTheTargetNamedOnTheCommandLine()
    {
        var order = new List<string>();
        var project = new LoomProject
        {
            Steps = [Step("top-level")],
            Targets = new() { ["build"] = new LoomTarget { Steps = [Step("build")] } },
        };

        Assert.Equal(0, await RunAsync(project, [Recording("step", order)], "--target", "build"));
        Assert.Equal(["build"], order);

        Assert.Equal(0, await RunAsync(project, [Recording("step", order)], "--target", "default"));
        Assert.Equal(["build", "top-level"], order);
    }

    [Fact]
    public async Task RunAsync_ContinueOnErrorRunsIndependentTargets()
    {
        var order = new List<string>();
        var project = new LoomProject
        {
            ContinueOnError = true,
            Targets = new()
            {
                ["lint"] = new LoomTarget { Steps = [new TaskStep { Task = "fail" }] },
                ["build"] = new LoomTarget { DependsOn = ["lint"], Steps = [Step("build")] },
                ["docs"] = new LoomTarget { Steps = [Step("docs")] },
                ["all"] = new LoomTarget { DependsOn = ["build", "docs"] },
            },
            DefaultTarget = "all",
        };
        ITask[] tasks = [Recording("step", order), new RecordingTask("fail", _ => throw new LoomTaskException("lint failed"))];

        Assert.Equal(1, await RunAsync(project, tasks));
        Assert.Equal(["docs"], order);
    }

    [Fact]
    public async Task RunAsync_ParallelTargetRunsItsStepsConcurrently()
    {
        using var bothStarted = new CountdownEvent(2);
        var task = new RecordingTask("wait", _ =>
        {
            bothStarted.Signal();
            Assert.True(bothStarted.Wait(TimeSpan.FromSeconds(10)), "The other step never started.");
        });
        var project = new LoomProject
        {
            Targets = new() { ["all"] = new LoomTarget { Parallel = true, Steps = [new TaskStep { Task = "wait", DisplayName = "a" }, new TaskStep { Task = "wait", DisplayName = "b" }] } },
        };

        Assert.Equal(0, await RunAsync(project, [task]));
    }

    [Theory]
    [InlineData("PullRequest", false)]
    [InlineData("pullrequest", false)]
    [InlineData("Manual", true)]
    public async Task RunAsync_WhenSkipsATargetWithoutFailing(string reason, bool runs)
    {
        var order = new List<string>();
        var project = new LoomProject
        {
            Variables = new Dictionary<string, string> { ["build_reason"] = reason, ["environment"] = "production" },
            Targets = new()
            {
                ["docker"] = new LoomTarget
                {
                    When = new()
                    {
                        ["build_reason"] = new LoomCondition { NotEqualTo = "PullRequest" },
                        ["ENVIRONMENT"] = new LoomCondition { EqualTo = "Production" },
                    },
                    Steps = [Step("docker")],
                },
                ["after"] = new LoomTarget { DependsOn = ["docker"], Steps = [Step("after")] },
            },
            DefaultTarget = "after",
        };

        Assert.Equal(0, await RunAsync(project, [Recording("step", order)]));
        Assert.Equal(runs ? ["docker", "after"] : ["after"], order);
    }

    [Fact]
    public async Task RunAsync_AConditionOnAnUndefinedVariableFailsTheTarget()
    {
        var logger = new CapturingLogger();
        var project = new LoomProject
        {
            Targets = new() { ["docker"] = new LoomTarget { When = new() { ["missing"] = new LoomCondition { EqualTo = "x" } }, Steps = [Step("docker")] } },
        };

        Assert.Equal(1, await RunAsync(project, [new RecordingTask("step")], logger));
        Assert.Contains(logger.Messages, m => m.Contains("'missing', which is not defined"));
    }

    [Fact]
    public async Task FinallySteps_RunForATargetAndTheProject()
    {
        var order = new List<string>();
        var project = new LoomProject
        {
            Targets = new()
            {
                ["test"] = new LoomTarget
                {
                    Steps = [new TaskStep { Task = "fail", DisplayName = "tests" }],
                    Finally = [Step("stop database")],
                },
            },
            Finally = [Step("remove temp files")],
        };

        var fail = new RecordingTask("fail", _ => throw new LoomTaskException("tests failed"));
        Assert.Equal(1, await RunAsync(project, [Recording("step", order), fail]));
        Assert.Equal(["stop database", "remove temp files"], order);
    }

    [Fact]
    public async Task Parameters_AreRequiredAndUsedLikeVariables()
    {
        var order = new List<string>();
        var project = new LoomProject
        {
            Parameters = new()
            {
                ["version"] = new LoomParameter { Description = "The version" },
                ["configuration"] = new LoomParameter { Default = "Release" },
            },
            Steps = [Step("pack $(version) $(configuration)")],
        };

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(1, await RunAsync(project, [Recording("step", order)])));
        Assert.Contains("version - The version", output);
        Assert.Empty(order);

        Assert.Equal(0, await RunAsync(project, [Recording("step", order)], "--set", "version=2.0.0"));
        Assert.Equal(["pack 2.0.0 Release"], order);
    }

    [Fact]
    public void Parameters_CannotShareANameWithAVariable()
    {
        var project = new LoomProject
        {
            Variables = new() { ["version"] = "1.0" },
            Parameters = new() { ["version"] = new LoomParameter() },
            Steps = [Step("a")],
        };

        Assert.Contains("already a variable", Assert.Throws<LoomException>(() => Workflow.FromProject(project, new TaskRegistry([new RecordingTask("step")]))).Message);
    }

    [Fact]
    public async Task List_ShowsTargetDescriptions()
    {
        var project = new LoomProject
        {
            Targets = new()
            {
                ["build"] = new LoomTarget { Description = "Compile it", Steps = [Step("compile")] },
                ["test"] = new LoomTarget { DependsOn = ["build"], Steps = [Step("test")] },
            },
            DefaultTarget = "test",
        };

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await RunAsync(project, [new RecordingTask("step")], "--list")));

        Assert.Contains("build           Compile it", output);
        Assert.Contains("test (default)  [depends on: build]", output);
    }

    private static TaskStep Step(string name) => new() { Task = "step", DisplayName = name };

    private static RecordingTask Recording(string name, List<string> order) => new(name, context =>
    {
        lock (order)
        {
            order.Add(context.DisplayName);
        }
    });

    private static Task<int> RunAsync(LoomProject project, ITask[] tasks, params string[] args) =>
        RunAsync(project, tasks, new CapturingLogger(), args);

    private static Task<int> RunAsync(LoomProject project, ITask[] tasks, CapturingLogger logger, params string[] args) =>
        Workflow.FromProject(project, new TaskRegistry(tasks)).RunAsync(RunArguments.Parse(args), logger);
}
