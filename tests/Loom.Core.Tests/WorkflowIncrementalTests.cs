namespace Loom.Core.Tests;

public sealed class WorkflowIncrementalTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("loom-incremental-").FullName;
    private int _runs;

    public WorkflowIncrementalTests()
    {
        Write("src/a.txt", "a");
        Write("src/b.txt", "b");
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task SecondRun_IsSkipped_AndDependentsStillRun()
    {
        var dependentRuns = 0;
        Workflow Build() => Concat()
            .Target("after", t => t.DependsOn("concat").Step("after", _ => dependentRuns++))
            .DefaultTarget("after");

        Assert.Equal(0, await RunAsync(Build()));
        var logger = new CapturingLogger();
        Assert.Equal(0, await RunAsync(Build(), logger));

        Assert.Equal(1, _runs);
        Assert.Equal(2, dependentRuns);
        Assert.Contains("Skipping target 'concat': up to date.", logger.Messages);
        Assert.Contains(logger.Messages, m => m.StartsWith("  concat ") && m.EndsWith("up to date"));
        Assert.True(File.Exists(Path.Combine(_directory, ".loom", "incremental.json")));
    }

    [Fact]
    public async Task ChangingAnInput_RunsAgain()
    {
        await RunAsync(Concat());
        Write("src/b.txt", "changed");
        await RunAsync(Concat());

        Assert.Equal(2, _runs);
        Assert.Equal("achanged", Read("out/all.txt"));
    }

    [Fact]
    public async Task AddingOrRemovingAnInputFile_RunsAgain()
    {
        await RunAsync(Concat());
        Write("src/c.txt", "c");
        await RunAsync(Concat());
        File.Delete(Path.Combine(_directory, "src/a.txt"));
        await RunAsync(Concat());

        Assert.Equal(3, _runs);
    }

    [Fact]
    public async Task OnlyTouchingAnInput_DoesNotRunAgain()
    {
        await RunAsync(Concat());
        File.SetLastWriteTimeUtc(Path.Combine(_directory, "src/a.txt"), DateTime.UtcNow.AddMinutes(5));
        await RunAsync(Concat());

        Assert.Equal(1, _runs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangingOrDeletingAnOutput_RunsAgain(bool delete)
    {
        await RunAsync(Concat());
        if (delete)
        {
            File.Delete(Path.Combine(_directory, "out/all.txt"));
        }
        else
        {
            Write("out/all.txt", "edited by hand");
        }

        await RunAsync(Concat());

        Assert.Equal(2, _runs);
        Assert.Equal("ab", Read("out/all.txt"));
    }

    [Fact]
    public async Task ChangingANamedVariable_RunsAgain_ButAnUnnamedOneDoesNot()
    {
        await RunAsync(Concat(), "--set", "configuration=Debug", "--set", "other=1");
        await RunAsync(Concat(), "--set", "configuration=Debug", "--set", "other=2");
        Assert.Equal(1, _runs);

        await RunAsync(Concat(), "--set", "configuration=Release", "--set", "other=2");
        Assert.Equal(2, _runs);
    }

    [Fact]
    public async Task ChangingAStepsExpandedInputs_RunsAgain()
    {
        Workflow Build() => new Workflow("test").Target("concat", t => t
            .Incremental(["src/*.txt"], ["out/**"])
            .Step("Concat for $(environment)", new RecordingTask("record", _ => { _runs++; Write("out/all.txt", "x"); })));

        await RunAsync(Build(), "--environment", "dev");
        await RunAsync(Build(), "--environment", "dev");
        await RunAsync(Build(), "--environment", "prod");

        Assert.Equal(2, _runs);
    }

    [Fact]
    public async Task AFailedRun_IsForgotten()
    {
        var fail = false;
        Workflow Build() => Concat(() =>
        {
            if (fail)
            {
                throw new LoomTaskException("broken");
            }
        });

        await RunAsync(Build());
        Write("src/a.txt", "changed");
        fail = true;
        Assert.Equal(1, await RunAsync(Build()));

        // Even back to the inputs of the last success, a failed run means it runs again.
        Write("src/a.txt", "a");
        fail = false;
        Assert.Equal(0, await RunAsync(Build()));
        Assert.Equal(3, _runs);
    }

    [Fact]
    public async Task Force_RunsAnUpToDateTarget_AndStillRecords()
    {
        await RunAsync(Concat());
        await RunAsync(Concat(), "--force");
        await RunAsync(Concat());

        Assert.Equal(2, _runs);
    }

    [Fact]
    public async Task StepFilter_NeitherSkipsNorRecords()
    {
        await RunAsync(Concat(), "--step", "Concat");
        await RunAsync(Concat(), "--step", "Concat");
        Assert.Equal(2, _runs);

        await RunAsync(Concat());
        await RunAsync(Concat());
        Assert.Equal(3, _runs);
    }

    [Fact]
    public async Task OutputsMatchingNothing_RunEveryTime()
    {
        var logger = new CapturingLogger();
        Workflow Build() => new Workflow("test").Target("t", t => t
            .Incremental(["src/*.txt"], ["nothing/**"])
            .Step("run", _ => _runs++));

        await RunAsync(Build(), logger);
        await RunAsync(Build());

        Assert.Equal(2, _runs);
        Assert.Contains(logger.Messages, m => m.Contains("outputs match no files"));
    }

    [Fact]
    public async Task AnUnreadableStateFile_IsAWarning()
    {
        Write(".loom/incremental.json", "{ not json");
        var logger = new CapturingLogger();

        Assert.Equal(0, await RunAsync(Concat(), logger));
        Assert.Equal(0, await RunAsync(Concat()));

        Assert.Equal(1, _runs);
        Assert.Contains(logger.Messages, m => m.Contains("couldn't be read"));
    }

    [Fact]
    public async Task AnInputPatternLeavingTheWorkingDirectory_FailsTheTarget()
    {
        var logger = new CapturingLogger();
        var workflow = new Workflow("test").Target("t", t => t.Incremental(["../*.txt"], ["out/**"]).Step("run", _ => _runs++));

        Assert.Equal(1, await RunAsync(workflow, logger));
        Assert.Equal(0, _runs);
        Assert.Contains(logger.Messages, m => m.Contains("must be relative"));
    }

    [Fact]
    public async Task DryRun_ShowsAnUpToDateTarget()
    {
        await RunAsync(Concat());

        var output = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(0, await Concat().RunAsync(["--dry-run", "--working-directory", _directory])));
        var forced = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(0, await Concat().RunAsync(["--dry-run", "--force", "--working-directory", _directory])));

        Assert.Contains("[concat] (up to date: skipped)", output);
        Assert.Contains("[concat] Concat", forced);
    }

    [Fact]
    public void Incremental_NeedsAnInputAndAnOutput()
    {
        Assert.Throws<ArgumentException>(() => new Workflow("test").Target("t", t => t.Incremental([], ["out/**"])));
        Assert.Throws<ArgumentException>(() => new Workflow("test").Target("t", t => t.Incremental(["src/**"], ["!out/**"])));
        Assert.Throws<InvalidOperationException>(() => new Workflow("test").Target("t", t => t.Finally(f => f.Incremental(["a"], ["b"]))));
    }

    [Fact]
    public async Task Json_IncrementalTargetIsSkippedTheSecondTime()
    {
        var path = Path.Combine(_directory, "project.loom.json");
        File.WriteAllText(path, """
            {
              "targets": {
                "concat": {
                  "incremental": { "inputs": ["src/*.txt"], "outputs": ["out/**"], "variables": ["configuration"] },
                  "steps": [ { "task": "record" } ]
                }
              }
            }
            """);

        var task = new RecordingTask("record", _ => { _runs++; Write("out/all.txt", "x"); });
        Task<int> Run() => Workflow.FromProject(LoomProjectLoader.Load(path), new TaskRegistry([task]))
            .RunAsync(RunArguments.Parse(["--working-directory", _directory]), new CapturingLogger());

        Assert.Equal(0, await Run());
        Assert.Equal(0, await Run());
        Assert.Equal(1, _runs);
    }

    [Theory]
    [InlineData("""{ "inputs": ["a"], "outputs": [] }""", "needs at least one input and one output")]
    [InlineData("""{ "inputs": ["a"], "outputs": ["b"], "output": ["c"] }""", "incremental has unknown properties: output.")]
    public void Json_RejectsABadIncremental(string incremental, string expected)
    {
        var path = Path.Combine(_directory, "bad.loom.json");
        File.WriteAllText(path, $$"""{ "targets": { "t": { "incremental": {{incremental}}, "steps": [ { "task": "x" } ] } } }""");

        Assert.Contains(expected, Assert.Throws<LoomException>(() => LoomProjectLoader.Load(path)).Message);
    }

    /// <summary>A target concatenating src/*.txt into out/all.txt, counting its runs.</summary>
    private Workflow Concat(Action? before = null) => new Workflow("test")
        .Target("concat", t => t
            .Incremental(["src/*.txt"], ["out/**"], ["configuration"])
            .Step("Concat", context =>
            {
                _runs++;
                before?.Invoke();
                var text = string.Concat(Directory.GetFiles(Path.Combine(_directory, "src"), "*.txt").Order(StringComparer.Ordinal).Select(File.ReadAllText));
                Write("out/all.txt", text);
            }));

    private Task<int> RunAsync(Workflow workflow, params string[] args) => RunAsync(workflow, new CapturingLogger(), args);

    private Task<int> RunAsync(Workflow workflow, CapturingLogger logger, params string[] args) =>
        workflow.RunAsync(RunArguments.Parse([.. args, "--working-directory", _directory]), logger);

    private void Write(string relativePath, string content)
    {
        var path = Path.Combine(_directory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private string Read(string relativePath) => File.ReadAllText(Path.Combine(_directory, relativePath));
}
