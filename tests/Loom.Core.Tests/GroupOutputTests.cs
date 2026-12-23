using Microsoft.Extensions.Logging;

namespace Loom.Core.Tests;

/// <summary><c>--group-output</c>: each target's lines held while it runs and printed as one block when it finishes.</summary>
public sealed class GroupOutputTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>
    /// a and b run at once and take turns to log, so their lines are bound to interleave as they
    /// happen: a1, b1, a2, b2.
    /// </summary>
    private static Workflow Interleaving(Action<Workflow>? configure = null, bool failA = false)
    {
        var aLogged = new TaskCompletionSource();
        var bLogged = new TaskCompletionSource();
        var workflow = new Workflow("test")
            .Target("a", t => t.Step("step a", async (ctx, _) =>
            {
                ctx.Workflow.Logger.LogInformation("a1");
                aLogged.SetResult();
                await bLogged.Task.WaitAsync(Patience);
                ctx.Workflow.Logger.LogInformation("a2");
                if (failA)
                {
                    throw new LoomTaskException("a broke");
                }
            }))
            .Target("b", t => t.Step("step b", async (ctx, _) =>
            {
                await aLogged.Task.WaitAsync(Patience);
                ctx.Workflow.Logger.LogInformation("b1");
                bLogged.SetResult();
                ctx.Workflow.Logger.LogInformation("b2");
            }))
            .Target("all", t => t.DependsOn("a", "b"));
        configure?.Invoke(workflow);
        return workflow;
    }

    private static async Task<(int ExitCode, List<string> Lines)> RunAsync(Workflow workflow, params string[] args)
    {
        var logger = new CapturingLogger();
        var exitCode = await workflow.RunAsync(RunArguments.Parse(["--target", "all", "--continue-on-error", .. args]), logger);
        return (exitCode, [.. logger.Messages]);
    }

    /// <summary>The index of each line that mentions <paramref name="target"/>'s label.</summary>
    private static List<int> LinesOf(List<string> lines, string target) =>
        [.. lines.Select((line, index) => (line, index)).Where(pair => pair.line.StartsWith($"[{target}]", StringComparison.Ordinal)).Select(pair => pair.index)];

    private static bool Contiguous(List<int> indexes) =>
        indexes.Count > 0 && indexes[^1] - indexes[0] == indexes.Count - 1;

    [Fact]
    public async Task WithoutIt_TheLinesInterleave()
    {
        var (exitCode, lines) = await RunAsync(Interleaving());

        Assert.Equal(0, exitCode);
        Assert.False(Contiguous(LinesOf(lines, "a")) && Contiguous(LinesOf(lines, "b")));
    }

    [Fact]
    public async Task WithIt_EachTargetsLinesComeTogether_InTheOrderTheyWereLogged()
    {
        var (exitCode, lines) = await RunAsync(Interleaving(), "--group-output");

        Assert.Equal(0, exitCode);
        var a = LinesOf(lines, "a");
        var b = LinesOf(lines, "b");
        Assert.True(Contiguous(a), string.Join(Environment.NewLine, lines));
        Assert.True(Contiguous(b), string.Join(Environment.NewLine, lines));
        Assert.Equal(["[a] ==> step a", "[a] a1", "[a] a2"], a.Select(index => lines[index]));
        Assert.Equal(["[b] ==> step b", "[b] b1", "[b] b2"], b.Select(index => lines[index]));
    }

    [Fact]
    public async Task TheWorkflowCanTurnItOn_AndARunCanTurnItOff()
    {
        var (_, on) = await RunAsync(Interleaving(w => w.GroupOutput()));
        var (_, off) = await RunAsync(Interleaving(w => w.GroupOutput()), "--no-group-output");

        Assert.True(Contiguous(LinesOf(on, "a")) && Contiguous(LinesOf(on, "b")));
        Assert.False(Contiguous(LinesOf(off, "a")) && Contiguous(LinesOf(off, "b")));
    }

    [Fact]
    public async Task AFailure_IsInItsTargetsBlock_AndStillInTheSummary()
    {
        var (exitCode, lines) = await RunAsync(Interleaving(failA: true), "--group-output");

        Assert.Equal(1, exitCode);
        var failure = lines.FindIndex(line => line.Contains("Step 'step a' failed: a broke"));
        var a = LinesOf(lines, "a");
        Assert.True(Contiguous(a));
        Assert.Equal(a[^1] + 1, failure);
        Assert.Contains(lines.Skip(failure + 1), line => line.Contains("a broke"));
    }

    [Fact]
    public async Task HeldLines_AreRedacted()
    {
        var workflow = new Workflow("test")
            .WithSecret("token", "hunter2-secret")
            .Target("a", t => t.Step("a", ctx => ctx.Workflow.Logger.LogInformation("using $(token): " + ctx.Workflow.Variables["token"])))
            .Target("b", t => t.Step("b", _ => { }))
            .Target("all", t => t.DependsOn("a", "b"));

        var (_, lines) = await RunAsync(workflow, "--group-output");

        Assert.DoesNotContain(lines, line => line.Contains("hunter2-secret"));
        Assert.Contains(lines, line => line.Contains("[a] using $(token): ***"));
    }

    [Fact]
    public async Task WhenNoTwoTargetsCanRunAtOnce_LinesAreNotHeld()
    {
        var logger = new CapturingLogger();
        var seenWhileRunning = false;
        var workflow = new Workflow("test")
            .Target("a", t => t.Step("a", ctx =>
            {
                ctx.Workflow.Logger.LogInformation("live line");
                seenWhileRunning = logger.Messages.Any(message => message.Contains("live line"));
            }))
            .Target("b", t => t.DependsOn("a").Step("b", _ => { }));

        await workflow.RunAsync(RunArguments.Parse(["--target", "b", "--group-output"]), logger);

        Assert.True(seenWhileRunning);
    }

    [Fact]
    public async Task InCI_EachBlockIsALogGroupNamedAfterItsTarget()
    {
        var output = await ConsoleCapture.CaptureAsync(async () =>
            await Interleaving().RunAsync(["--target", "all", "--group-output", "--ci", "github", "--no-ci-summary"]));
        var lines = output.Split(Environment.NewLine);

        // Each target's group holds its lines, whichever finished first: its own ::endgroup:: is
        // the first one after its ::group::.
        foreach (var target in new[] { "a", "b" })
        {
            var start = Array.IndexOf(lines, $"::group::{target}");
            var end = Array.FindIndex(lines, start + 1, line => line == "::endgroup::");
            Assert.True(start >= 0 && end > start, output);
            var inside = lines[(start + 1)..end];
            Assert.Equal(3, inside.Count(line => line.Contains($"[{target}] ", StringComparison.Ordinal)));
            Assert.All(inside, line => Assert.Contains($"[{target}] ", line));
        }

        // No group per step: the target's block is the group.
        Assert.DoesNotContain("::group::step a", output);
    }

    [Fact]
    public async Task InCI_WithoutIt_EachStepStillGetsItsOwnGroup()
    {
        var output = await ConsoleCapture.CaptureAsync(async () =>
            await new Workflow("test").Step("only step", _ => { }).RunAsync(["--ci", "github", "--no-ci-summary"]));

        Assert.Contains("::group::only step", output);
    }

    [Fact]
    public void TheOptions_AreParsed()
    {
        Assert.True(RunArguments.Parse(["--group-output"]).GroupOutput);
        Assert.False(RunArguments.Parse(["--no-group-output"]).GroupOutput);
        Assert.Null(RunArguments.Parse([]).GroupOutput);
    }

    [Fact]
    public void AJsonProject_TurnsItOnWithGroupOutput()
    {
        var directory = Directory.CreateTempSubdirectory("loom-group-").FullName;
        try
        {
            var path = Path.Combine(directory, "build.loom.json");
            File.WriteAllText(path, """{ "groupOutput": true, "steps": [{ "task": "exec", "inputs": { "command": "dotnet" } }] }""");

            Assert.True(LoomProjectLoader.Load(path).GroupOutput);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
