using System.Collections.Concurrent;
using System.Text.Json;

namespace Loom.Core.Tests;

/// <summary><c>.Exclusive(...)</c>: targets that need a shared resource to themselves never run at the same time.</summary>
public sealed class ExclusiveTargetTests
{
    /// <summary>Counts how many steps are inside at once, and the most there ever were.</summary>
    private sealed class Overlap
    {
        private int _inside;
        private int _most;

        public int Most => _most;

        public ConcurrentQueue<string> Events { get; } = new();

        public async Task EnterAsync(string name, int milliseconds = 60)
        {
            var now = Interlocked.Increment(ref _inside);
            InterlockedMax(ref _most, now);
            Events.Enqueue($"start {name}");
            await Task.Delay(milliseconds);
            Events.Enqueue($"end {name}");
            Interlocked.Decrement(ref _inside);
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
            {
            }
        }
    }

    private static Task<int> RunAsync(Workflow workflow, CapturingLogger logger, params string[] args) =>
        workflow.RunAsync(RunArguments.Parse(args), logger);

    [Fact]
    public async Task TargetsSharingAResource_NeverOverlap_AndAllRun()
    {
        var overlap = new Overlap();
        var workflow = new Workflow("test")
            .Target("a", t => t.Exclusive("database").Step("a", (_, _) => overlap.EnterAsync("a")))
            .Target("b", t => t.Exclusive("database").Step("b", (_, _) => overlap.EnterAsync("b")))
            .Target("c", t => t.Exclusive("database").Step("c", (_, _) => overlap.EnterAsync("c")))
            .Target("all", t => t.DependsOn("a", "b", "c"));

        Assert.Equal(0, await RunAsync(workflow, new CapturingLogger(), "--target", "all"));

        Assert.Equal(1, overlap.Most);
        Assert.Equal(6, overlap.Events.Count);
    }

    [Fact]
    public async Task TargetsWithDifferentResources_StillRunTogether()
    {
        // Each waits for the other to start, so this only passes if they really run at once.
        var aStarted = new TaskCompletionSource();
        var bStarted = new TaskCompletionSource();
        var workflow = new Workflow("test")
            .Target("a", t => t.Exclusive("database").Step("a", async (_, _) =>
            {
                aStarted.SetResult();
                await bStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }))
            .Target("b", t => t.Exclusive("output").Step("b", async (_, _) =>
            {
                bStarted.SetResult();
                await aStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }))
            .Target("all", t => t.DependsOn("a", "b"));

        Assert.Equal(0, await RunAsync(workflow, new CapturingLogger(), "--target", "all"));
    }

    [Fact]
    public async Task ResourceNames_IgnoreCase()
    {
        var overlap = new Overlap();
        var workflow = new Workflow("test")
            .Target("a", t => t.Exclusive("Database").Step("a", (_, _) => overlap.EnterAsync("a")))
            .Target("b", t => t.Exclusive("database").Step("b", (_, _) => overlap.EnterAsync("b")))
            .Target("all", t => t.DependsOn("a", "b"));

        await RunAsync(workflow, new CapturingLogger(), "--target", "all");

        Assert.Equal(1, overlap.Most);
    }

    [Fact]
    public async Task Waiting_IsLogged_NamingWhoHasTheResource()
    {
        var workflow = new Workflow("test")
            .Target("a", t => t.Exclusive("database").Step("a", (_, _) => Task.Delay(100)))
            .Target("b", t => t.Exclusive("database").Step("b", (_, _) => Task.Delay(100)))
            .Target("all", t => t.DependsOn("a", "b"));
        var logger = new CapturingLogger();

        await RunAsync(workflow, logger, "--target", "all");

        Assert.Contains(logger.Messages, m =>
            m.Contains("Target 'b' is waiting for 'database', which 'a' is using.")
            || m.Contains("Target 'a' is waiting for 'database', which 'b' is using."));
    }

    [Fact]
    public async Task TheResourceIsHeld_UntilTheTargetsFinallyStepsHaveRun()
    {
        var overlap = new Overlap();
        var workflow = new Workflow("test")
            .Target("a", t => t.Exclusive("database")
                .Step("a", (_, _) => overlap.EnterAsync("a"))
                .Finally(f => f.Step("a cleanup", (_, _) => overlap.EnterAsync("a cleanup"))))
            .Target("b", t => t.Exclusive("database")
                .Step("b", (_, _) => overlap.EnterAsync("b"))
                .Finally(f => f.Step("b cleanup", (_, _) => overlap.EnterAsync("b cleanup"))))
            .Target("all", t => t.DependsOn("a", "b"));

        await RunAsync(workflow, new CapturingLogger(), "--target", "all");

        // Whichever went first, its cleanup ended before the other started.
        var events = overlap.Events.ToList();
        var first = events[0][6..];
        var second = first == "a" ? "b" : "a";
        Assert.True(events.IndexOf($"end {first} cleanup") < events.IndexOf($"start {second}"), string.Join(", ", events));
    }

    [Fact]
    public async Task ResourcesNamedInAnyOrder_DontDeadlock()
    {
        var workflow = new Workflow("test")
            .Target("a", t => t.Exclusive("x", "y").Step("a", (_, _) => Task.Delay(30)))
            .Target("b", t => t.Exclusive("y", "x").Step("b", (_, _) => Task.Delay(30)))
            .Target("c", t => t.Exclusive("y").Step("c", (_, _) => Task.Delay(30)))
            .Target("d", t => t.Exclusive("x").Step("d", (_, _) => Task.Delay(30)))
            .Target("all", t => t.DependsOn("a", "b", "c", "d"));

        var run = RunAsync(workflow, new CapturingLogger(), "--target", "all");

        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public async Task ADependencyThatSharesTheResource_IsFine()
    {
        var workflow = new Workflow("test")
            .Target("migrate", t => t.Exclusive("database").Step("migrate", _ => { }))
            .Target("test", t => t.DependsOn("migrate").Exclusive("database").Step("test", _ => { }));

        Assert.Equal(0, await RunAsync(workflow, new CapturingLogger(), "--target", "test").WaitAsync(TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public async Task FailFast_ATargetStillWaiting_DoesntRun()
    {
        var ran = new ConcurrentQueue<string>();
        var workflow = new Workflow("test")
            .Target("a", t => t.Exclusive("database").Step("a", _ => { ran.Enqueue("a"); throw new LoomTaskException("a broke"); }))
            .Target("b", t => t.Exclusive("database").Step("b", _ => { ran.Enqueue("b"); throw new LoomTaskException("b broke"); }))
            .Target("all", t => t.DependsOn("a", "b"));

        Assert.Equal(1, await RunAsync(workflow, new CapturingLogger(), "--target", "all"));

        Assert.Single(ran);
    }

    [Fact]
    public async Task ContinueOnError_AFailedTarget_ReleasesTheResource()
    {
        var ran = new ConcurrentQueue<string>();
        var workflow = new Workflow("test")
            .Target("a", t => t.Exclusive("database").Step("a", _ => { ran.Enqueue("a"); throw new LoomTaskException("a broke"); }))
            .Target("b", t => t.Exclusive("database").Step("b", _ => { ran.Enqueue("b"); throw new LoomTaskException("b broke"); }))
            .Target("all", t => t.DependsOn("a", "b"));

        Assert.Equal(1, await RunAsync(workflow, new CapturingLogger(), "--target", "all", "--continue-on-error").WaitAsync(TimeSpan.FromSeconds(20)));

        Assert.Equal(2, ran.Count);
    }

    [Fact]
    public void AResource_NeedsAName()
    {
        var error = Assert.Throws<ArgumentException>(() => new Workflow("test").Target("a", t => t.Exclusive(" ")));

        Assert.Contains("Target 'a': an exclusive resource needs a name.", error.Message);
    }

    [Fact]
    public async Task List_ShowsEachTargetsResources()
    {
        var workflow = new Workflow("test")
            .Target("a", t => t.Exclusive("database", "port-5432").Step("a", _ => { }));

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--list"]));
        var json = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--list", "--json"]));

        Assert.Contains("[exclusive: database, port-5432]", output);
        var target = JsonDocument.Parse(json).RootElement.GetProperty("targets")[0];
        Assert.Equal(["database", "port-5432"], target.GetProperty("exclusive").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task DryRun_SaysWhichTargetsTakeTurns()
    {
        var workflow = new Workflow("test")
            .Target("a", t => t.Exclusive("database").Step("a", _ => { }))
            .Target("b", t => t.Exclusive("database").Step("b", _ => { }))
            .Target("c", t => t.Step("c", _ => { }))
            .Target("all", t => t.DependsOn("a", "b", "c"));

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--target", "all", "--dry-run"]));

        Assert.Contains("  a, b take turns: each needs 'database' to itself", output);
    }

    [Fact]
    public async Task AJsonProject_NamesResourcesWithExclusive()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("loom-exclusive-").FullName, "build.loom.json");
        File.WriteAllText(path, """
            {
              "targets": {
                "a": { "exclusive": ["database"], "steps": [{ "task": "exec", "inputs": { "program": "dotnet" } }] }
              }
            }
            """);
        try
        {
            Assert.Equal(["database"], LoomProjectLoader.Load(path).Targets["a"].Exclusive);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }
}
