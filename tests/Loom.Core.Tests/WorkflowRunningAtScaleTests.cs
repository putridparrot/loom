using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Loom.Core.Tests;

public class WorkflowRunningAtScaleTests
{
    // ---- Labels ----

    [Fact]
    public async Task Labels_AreLeftOutWhenOnlyOneThingRunsAtATime()
    {
        var logger = new CapturingLogger();
        var workflow = new Workflow("test")
            .Target("build", t => t.Step("compile", ctx => ctx.Workflow.Logger.LogInformation("compiling")))
            .Target("test", t => t.DependsOn("build").Step("unit", _ => { }))
            .DefaultTarget("test");

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), logger));

        Assert.Contains("==> compile", logger.Messages);
        Assert.Contains("compiling", logger.Messages);
    }

    [Fact]
    public async Task Labels_NameTheTargetWhenTargetsCanRunTogether()
    {
        var logger = new CapturingLogger();
        var workflow = new Workflow("test")
            .Target("lint", t => t.Step("lint", ctx => ctx.Workflow.Logger.LogInformation("linting")))
            .Target("build", t => t.Step("compile", _ => { }))
            .Target("all", t => t.DependsOn("lint", "build"))
            .DefaultTarget("all");

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), logger));

        Assert.Contains("[lint] ==> lint", logger.Messages);
        Assert.Contains("[lint] linting", logger.Messages);
        Assert.Contains("[build] ==> compile", logger.Messages);
    }

    [Fact]
    public async Task Labels_NameTheStepInAParallelTarget()
    {
        var logger = new CapturingLogger();
        var workflow = new Workflow("test").Target("test", t => t
            .Parallel()
            .Step("unit", ctx => ctx.Workflow.Logger.LogInformation("unit output"))
            .Step("integration", _ => { }));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), logger));

        Assert.Contains("[unit] ==> unit", logger.Messages);
        Assert.Contains("[unit] unit output", logger.Messages);
        Assert.Contains("[integration] ==> integration", logger.Messages);
    }

    [Fact]
    public async Task Labels_NameTargetAndStepWhenBothCouldOverlap_AndAreRedacted()
    {
        var logger = new CapturingLogger();
        var workflow = new Workflow("test")
            .WithSecret("token", "s3cret-value")
            .Target("lint", t => t.Step("lint", _ => { }))
            .Target("test", t => t.Parallel().Step("use $(token)", _ => { }).Step("other", _ => { }))
            .Target("all", t => t.DependsOn("lint", "test"))
            .DefaultTarget("all");

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), logger));

        Assert.Contains("[test/use ***] ==> use ***", logger.Messages);
        Assert.Contains("[test/other] ==> other", logger.Messages);
        Assert.DoesNotContain(logger.Messages, m => m.Contains("s3cret-value"));
    }

    // ---- Parallelism ----

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task MaxParallel_LimitsHowManyStepsRunAtOnce(int limit)
    {
        var tracker = new ConcurrencyTracker(expectedOverlap: limit);
        var workflow = new Workflow("test")
            .Target("a", t => t.Parallel().Step("a1", tracker.Step).Step("a2", tracker.Step).Step("a3", tracker.Step))
            .Target("b", t => t.Parallel().Step("b1", tracker.Step).Step("b2", tracker.Step))
            .Target("all", t => t.DependsOn("a", "b"))
            .DefaultTarget("all");

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse(["--max-parallel", $"{limit}"]), new CapturingLogger()));

        Assert.Equal(limit, tracker.Max);
        Assert.Equal(5, tracker.Completed);
    }

    [Fact]
    public async Task MaxParallel_TheWorkflowDefaultIsOverriddenOnTheCommandLine()
    {
        var tracker = new ConcurrencyTracker();
        Workflow Build() => new Workflow("test")
            .MaxParallel(1)
            .Target("t", t => t.Parallel().Step("1", tracker.Step).Step("2", tracker.Step).Step("3", tracker.Step));

        await Build().RunAsync(RunArguments.Parse([]), new CapturingLogger());
        Assert.Equal(1, tracker.Max);

        tracker = new ConcurrencyTracker(expectedOverlap: 2);
        await Build().RunAsync(RunArguments.Parse(["--max-parallel", "3"]), new CapturingLogger());
        Assert.True(tracker.Max > 1, $"expected steps to overlap, max was {tracker.Max}");
    }

    [Fact]
    public async Task MaxParallel_ACancelledRunStopsStepsWaitingForASlot()
    {
        // The steps start in no fixed order, so whichever gets the one slot first is the one that fails.
        var ran = new List<string>();
        void Run(string name)
        {
            lock (ran)
            {
                ran.Add(name);
                if (ran.Count == 1)
                {
                    throw new LoomTaskException("broken");
                }
            }
        }

        var workflow = new Workflow("test").Target("t", t => t
            .Parallel()
            .Step("first", _ => Run("first"))
            .Step("second", _ => Run("second"))
            .Step("third", _ => Run("third")));

        Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse(["--max-parallel", "1"]), new CapturingLogger()));

        // Fail-fast: the run is cancelled before the failed step frees its slot, so the steps waiting for it never start.
        Assert.Single(ran);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("two")]
    public void MaxParallel_MustBeAPositiveNumber(string value) =>
        Assert.Contains("at least 1", Assert.Throws<LoomException>(() => RunArguments.Parse(["--max-parallel", value])).Message);

    [Fact]
    public void MaxParallel_InCSharpMustBePositive() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Workflow("test").MaxParallel(0));

    // ---- Parameters required by a target ----

    private static Workflow Publishing(Action<string>? onPublish = null) => new Workflow("test")
        .WithParameter("api_key", "API key", fromEnvironment: "LOOM_TEST_UNSET_API_KEY", secret: true)
        .Target("build", t => t.Step("compile", _ => { }))
        .Target("publish", t => t.DependsOn("build").Requires("api_key").Step("push", ctx => onPublish?.Invoke(ctx.Workflow.Variables["api_key"])))
        .DefaultTarget("build");

    [Fact]
    public async Task Requires_IsOnlyCheckedWhenTheTargetIsInThePlan()
    {
        Assert.Equal(0, await Publishing().RunAsync(RunArguments.Parse([]), new CapturingLogger()));

        var output = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(1, await Publishing().RunAsync(RunArguments.Parse(["--target", "publish"]), new CapturingLogger())));
        Assert.Contains("api_key - API key (or set the environment variable LOOM_TEST_UNSET_API_KEY) [needed by 'publish']", output);

        string? used = null;
        Assert.Equal(0, await Publishing(key => used = key).RunAsync(RunArguments.Parse(["--target", "publish", "--set", "api_key=abc"]), new CapturingLogger()));
        Assert.Equal("abc", used);
    }

    [Fact]
    public async Task Requires_AnUnknownParameterIsAnError()
    {
        var workflow = new Workflow("test").Target("t", t => t.Requires("nope").Step("s", _ => { }));

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger())));

        Assert.Contains("Target 't' requires 'nope', which isn't a parameter", output);
    }

    [Fact]
    public async Task Requires_IsShownByList()
    {
        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await Publishing().RunAsync(["--list"])));

        Assert.Contains("api_key  API key (required by publish, secret, or environment variable LOOM_TEST_UNSET_API_KEY)", output);
    }

    // ---- Report ----

    [Fact]
    public async Task Report_DescribesTargetsStepsAndFailures()
    {
        var path = Path.Combine(Path.GetTempPath(), $"loom-report-{Guid.NewGuid()}", "run.json");
        try
        {
            var attempts = 0;
            var workflow = new Workflow("Reporting")
                .WithSecret("token", "s3cret-value")
                .Target("build", t => t.Step("compile", _ =>
                {
                    if (++attempts < 2)
                    {
                        throw new LoomTaskException("flaky");
                    }
                }, retries: 1))
                .Target("lint", t => t.Step("lint with $(token)", _ => throw new LoomTaskException("bad token s3cret-value")))
                .Target("publish", t => t.DependsOn("lint").Step("push", _ => { }))
                .Target("all", t => t.DependsOn("build", "publish"))
                .DefaultTarget("all")
                .Finally(f => f.Step("cleanup", _ => { }));

            Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse(["--continue-on-error", "--report", path]), new CapturingLogger()));

            var text = File.ReadAllText(path);
            Assert.DoesNotContain("s3cret-value", text);

            using var report = JsonDocument.Parse(text);
            var root = report.RootElement;
            Assert.Equal("Reporting", root.GetProperty("workflow").GetString());
            Assert.Equal("all", root.GetProperty("target").GetString());
            Assert.Equal("failed", root.GetProperty("result").GetString());
            Assert.Equal(1, root.GetProperty("exitCode").GetInt32());

            var targets = root.GetProperty("targets").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!, t => t.GetProperty("status").GetString());
            Assert.Equal("succeeded", targets["build"]);
            Assert.Equal("failed", targets["lint"]);
            Assert.Equal("skipped-dependency-failed", targets["publish"]);
            Assert.Equal("succeeded", targets["(finally)"]);

            var steps = root.GetProperty("steps").EnumerateArray().ToList();
            var compile = steps.Single(s => s.GetProperty("name").GetString() == "compile");
            Assert.Equal("succeeded", compile.GetProperty("status").GetString());
            Assert.Equal(2, compile.GetProperty("attempts").GetInt32());
            var lint = steps.Single(s => s.GetProperty("target").GetString() == "lint");
            Assert.Equal("lint with ***", lint.GetProperty("name").GetString());
            Assert.Equal("bad token ***", lint.GetProperty("error").GetString());
            Assert.True(steps.Single(s => s.GetProperty("name").GetString() == "cleanup").GetProperty("finally").GetBoolean());

            var failure = Assert.Single(root.GetProperty("failures").EnumerateArray());
            Assert.Equal("lint", failure.GetProperty("target").GetString());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public async Task Report_RecordsACancelledRun()
    {
        var path = Path.Combine(Path.GetTempPath(), $"loom-report-{Guid.NewGuid()}.json");
        try
        {
            var workflow = new Workflow("test").Step("build", _ => { });

            Assert.Equal(130, await workflow.RunAsync(RunArguments.Parse(["--report", path]), new CapturingLogger(), new CancellationToken(canceled: true)));

            using var report = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal("cancelled", report.RootElement.GetProperty("result").GetString());
            Assert.Equal("not-run", report.RootElement.GetProperty("targets")[0].GetProperty("status").GetString());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Report_PathIsMadeFull() =>
        Assert.Equal(Path.GetFullPath("out/run.json"), RunArguments.Parse(["--report", "out/run.json"]).ReportPath);

    // ---- JSON ----

    [Fact]
    public async Task Json_RequiresAndMaxParallel()
    {
        var project = new LoomProject
        {
            MaxParallel = 1,
            Parameters = new() { ["key"] = new LoomParameter() },
            Targets = new()
            {
                ["build"] = new LoomTarget { Steps = [new TaskStep { Task = "step" }] },
                ["publish"] = new LoomTarget { Requires = ["key"], Steps = [new TaskStep { Task = "step" }] },
            },
            DefaultTarget = "build",
        };

        var workflow = Workflow.FromProject(project, new TaskRegistry([new RecordingTask("step")]));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
        await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse(["--target", "publish"]), new CapturingLogger())));
    }

    /// <param name="expectedOverlap">
    /// Until this many steps have run at once, each step waits (up to 5 s) for the others, so a
    /// slow or busy machine can't make steps that should overlap run one after another.
    /// </param>
    private sealed class ConcurrencyTracker(int expectedOverlap = 1)
    {
        private int _running;
        private int _max;
        private int _completed;

        public int Max => _max;

        public int Completed => _completed;

        public void Step(StepContext context)
        {
            var now = Interlocked.Increment(ref _running);
            int seen;
            while (now > (seen = _max) && Interlocked.CompareExchange(ref _max, now, seen) != seen)
            {
            }

            SpinWait.SpinUntil(() => Volatile.Read(ref _max) >= expectedOverlap, TimeSpan.FromSeconds(5));
            Thread.Sleep(60);
            Interlocked.Decrement(ref _running);
            Interlocked.Increment(ref _completed);
        }
    }
}
