using System.Text.Json;
using Loom.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Core.Tests;

/// <summary><c>--affected-files</c> and <c>--affected-since</c>: running only the targets a change affects.</summary>
public sealed class AffectedTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-affected-").FullName;
    private readonly List<string> _ran = [];

    public void Dispose()
    {
        // Git marks its object files read-only, which stops Windows deleting them.
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
    }

    private void Record(string name)
    {
        lock (_ran)
        {
            _ran.Add(name);
        }
    }

    // lib <- api <- all, and restore <- web <- all. Only restore has no paths.
    private Workflow Monorepo() => new Workflow("test")
        .Target("restore", t => t.Step("restore", _ => Record("restore")))
        .Target("lib", t => t.Paths("libs/core/**").Step("lib", _ => Record("lib")))
        .Target("api", t => t.Paths("src/Api/**", "!**/*.md").DependsOn("lib").Step("api", _ => Record("api")))
        .Target("web", t => t.Paths("apps/web/**").DependsOn("restore").Step("web", _ => Record("web")))
        .Target("all", t => t.DependsOn("api", "web"))
        .DefaultTarget("all");

    private RunArguments Changed(params string[] files) => new() { WorkingDirectory = _root, AffectedFiles = files };

    private async Task<string[]> Ran(Workflow workflow, RunArguments options, CapturingLogger? logger = null)
    {
        _ran.Clear();
        Assert.Equal(0, await workflow.RunAsync(options, logger ?? new CapturingLogger()));
        return [.. _ran.Order()];
    }

    private async Task<string> Fails(Workflow workflow, RunArguments options)
    {
        var exitCode = 0;
        var output = await ConsoleCapture.CaptureAsync(async () => exitCode = await workflow.RunAsync(options, new CapturingLogger()));
        Assert.Equal(1, exitCode);
        Assert.Empty(_ran);
        return output;
    }

    [Fact]
    public async Task OnlyTheTargetWhosePathsMatch_AndWhatItNeeds_Run() =>
        Assert.Equal(["restore", "web"], await Ran(Monorepo(), Changed("apps/web/index.ts")));

    [Fact]
    public async Task ATargetIsAffected_WhenOneItDependsOnIs() =>
        Assert.Equal(["api", "lib"], await Ran(Monorepo(), Changed("libs/core/a.cs")));

    [Fact]
    public async Task ADependencyOfAnAffectedTarget_RunsThoughItIsNotAffected() =>
        Assert.Equal(["api", "lib"], await Ran(Monorepo(), Changed("src/Api/Program.cs")));

    [Theory]
    [InlineData("docs/readme.md")]
    [InlineData("src/Api/readme.md")]
    public async Task NothingRuns_WhenNoPathsMatch(string file) =>
        Assert.Empty(await Ran(Monorepo(), Changed(file)));

    [Fact]
    public async Task AnEmptyList_MeansNothingChanged_AndNoList_RunsEverything()
    {
        Assert.Empty(await Ran(Monorepo(), Changed()));
        Assert.Equal(["api", "lib", "restore", "web"], await Ran(Monorepo(), new RunArguments { WorkingDirectory = _root }));
    }

    [Fact]
    public async Task ATargetWithoutPaths_Runs_WhenRequestedDirectlyOrThroughAGroup()
    {
        var workflow = Monorepo().Target("lint", t => t.Step("lint", _ => Record("lint"))).Target("ci", t => t.DependsOn("all", "lint"));

        Assert.Equal(["lint"], await Ran(workflow, Changed("docs/a.md") with { Target = "ci" }));
        Assert.Equal(["restore"], await Ran(workflow, Changed("docs/a.md") with { Target = "restore" }));
    }

    [Fact]
    public async Task ATargetWithStepsButNoPaths_NeedsEverythingItDependsOn()
    {
        var workflow = Monorepo().Target("deploy", t => t.DependsOn("all").Step("deploy", _ => Record("deploy")));

        Assert.Equal(["api", "deploy", "lib", "restore", "web"], await Ran(workflow, Changed("docs/a.md") with { Target = "deploy" }));
    }

    [Fact]
    public async Task SkippingAChangedDependency_StillAffectsWhatNeedsIt()
    {
        Assert.Equal(["api"], await Ran(Monorepo(), Changed("libs/core/a.cs") with { Skip = ["lib"] }));
        Assert.Equal(["api"], await Ran(Monorepo(), Changed("libs/core/a.cs") with { Target = "api", NoDependencies = true }));
    }

    [Fact]
    public async Task IncrementalInputs_StandInForPaths()
    {
        var workflow = new Workflow("test")
            .Target("a", t => t.Incremental(["a/**"], ["out/**"]).Step("a", _ => Record("a")))
            .Target("b", t => t.Incremental(["b/**"], ["out/**"]).Paths("other/**").Step("b", _ => Record("b")))
            .Target("c", t => t.Incremental(["$(set_by_a_step)/**"], ["out/**"]).When(_ => true).Step("c", _ => Record("c")))
            .Target("all", t => t.DependsOn("a", "b"));

        Assert.Equal(["a"], await Ran(workflow, Changed("a/x", "b/x") with { Target = "all" }));

        // Its variable isn't known yet, so Loom can't tell, and the target runs (then fails its own check, as without --affected-files).
        var output = await ConsoleCapture.CaptureAsync(() => workflow.RunAsync(Changed("a/x") with { Target = "c", DryRun = true }, null));
        Assert.Contains("[c] runs: its incremental inputs use $(set_by_a_step), which isn't known until the run", output);
    }

    [Fact]
    public async Task Paths_ExpandVariablesAndParameters_AndOnlyExcludesMeansEverythingElse()
    {
        var workflow = new Workflow("test")
            .WithVariable("app", "$(name)-app")
            .WithParameter("name", defaultValue: "web")
            .Target("x", t => t.Paths("apps/$(app)/**").Step("x", _ => Record("x")))
            .Target("y", t => t.Paths("!docs/**").Step("y", _ => Record("y")))
            .Target("all", t => t.DependsOn("x", "y"))
            .DefaultTarget("all");

        Assert.Equal(["x", "y"], await Ran(workflow, Changed("apps/web-app/a.ts")));
        Assert.Empty(await Ran(workflow, Changed("docs/a.md")));
    }

    [Fact]
    public async Task AnUndefinedVariableInPaths_IsAnErrorNamingTheTarget()
    {
        var output = await Fails(new Workflow("test").Target("x", t => t.Paths("$(nope)/**").Step("x", _ => Record("x"))), Changed("a"));

        Assert.Contains("Target 'x': paths: Variable 'nope'", output);
    }

    [Fact]
    public async Task AParameterOnlyAnUnaffectedTargetRequires_IsNotMissing()
    {
        var workflow = Monorepo()
            .WithParameter("key")
            .Target("publish", t => t.Paths("src/Api/**").Requires("key").Step("publish", _ => Record("publish")))
            .Target("ci", t => t.DependsOn("web", "publish"));

        Assert.Equal(["restore", "web"], await Ran(workflow, Changed("apps/web/a") with { Target = "ci" }));
        Assert.Contains("key", await Fails2(workflow, Changed("src/Api/a") with { Target = "ci" }));

        async Task<string> Fails2(Workflow w, RunArguments options)
        {
            _ran.Clear();
            return await Fails(w, options);
        }
    }

    [Fact]
    public async Task PathsOutsideTheWorkingDirectory_AndLoomsOwnState_DoNotCount()
    {
        var workflow = new Workflow("test").Target("x", t => t.Paths("**").Step("x", _ => Record("x")));

        Assert.Empty(await Ran(workflow, Changed("../other/a.cs", ".loom/incremental.json")));
        Assert.Equal(["x"], await Ran(workflow, Changed(Path.Combine(_root, "a.cs"))));
        Assert.Equal(["x"], await Ran(workflow, Changed("./sub/a.cs")));
    }

    [Fact]
    public async Task TheSummaryLogAndReport_SayWhatWasNotAffected()
    {
        var logger = new CapturingLogger();
        var report = Path.Combine(_root, "run.json");

        await Ran(Monorepo(), Changed("apps/web/a") with { ReportPath = report }, logger);

        Assert.Contains("1 changed file(s) given with --affected-files: running 3 of 5 target(s).", logger.Messages);
        Assert.Contains("  api      not affected", logger.Messages);
        using var json = JsonDocument.Parse(File.ReadAllText(report));
        var statuses = json.RootElement.GetProperty("targets").EnumerateArray()
            .ToDictionary(target => target.GetProperty("name").GetString()!, target => target.GetProperty("status").GetString());
        Assert.Equal("not-affected", statuses["lib"]);
        Assert.Equal("succeeded", statuses["web"]);
    }

    [Fact]
    public async Task DryRun_SaysWhyEachTargetRunsOrDoesNot()
    {
        var output = await ConsoleCapture.CaptureAsync(() => Monorepo().RunAsync(Changed("apps/web/a.ts") with { DryRun = true }, null));

        Assert.Contains("1 changed file(s) given with --affected-files:", output);
        Assert.Contains("[web] runs: apps/web/a.ts changed", output);
        Assert.Contains("[restore] runs: 'web' needs it", output);
        Assert.Contains("[all] runs: it groups 'web', which runs", output);
        Assert.Contains("[api] not affected: no changed file matches src/Api/**, !**/*.md", output);
        Assert.DoesNotContain("  [api] api", output);

        output = await ConsoleCapture.CaptureAsync(() => Monorepo().RunAsync(Changed("libs/core/a.cs") with { DryRun = true }, null));
        Assert.Contains("[api] runs: it depends on 'lib', which is affected", output);
        Assert.Contains("[restore] not affected: nothing that needs it is affected", output);
        Assert.Empty(_ran);
    }

    [Fact]
    public async Task InJson_PathsTakeMatrixValues()
    {
        var file = Path.Combine(_root, "build.loom.json");
        File.WriteAllText(file, """
            {
              "targets": {
                "test": {
                  "matrix": { "app": [ "web", "api" ] },
                  "paths": [ "apps/$(matrix.app)/**" ],
                  "steps": [ { "task": "record" } ]
                }
              }
            }
            """);
        var workflow = Workflow.FromProject(LoomProjectLoader.Load(file), new TaskRegistry([new RecordTask()]));

        var output = await ConsoleCapture.CaptureAsync(() => workflow.RunAsync(Changed("apps/api/a") with { Target = "test", DryRun = true }, null));

        Assert.Contains("[test-api] runs", output);
        Assert.Contains("[test-web] not affected", output);
    }

    [Fact]
    public void AnEmptyPattern_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => new Workflow("test").Target("x", t => t.Paths(" ")));

        var file = Path.Combine(_root, "build.loom.json");
        File.WriteAllText(file, """{ "targets": { "x": { "paths": [ "" ] } } }""");
        Assert.Contains("'paths' has an empty pattern", Assert.Throws<LoomException>(() => LoomProjectLoader.Load(file)).Message);
    }

    [Fact]
    public void Parse_ReadsTheOptionsAndTheList()
    {
        var list = Path.Combine(_root, "changed.txt");
        File.WriteAllText(list, "a b.cs\r\n\n\"caf\\303\\251 \\\"x\\\".ts\"\nz.cs\n");

        Assert.Equal(["a b.cs", "café \"x\".ts", "z.cs"], RunArguments.Parse(["--affected-files", list]).AffectedFiles);
        Assert.Equal(["a.cs", "b\nc.cs"], ChangedFiles.ParseList("a.cs\0b\nc.cs\0"));

        var since = RunArguments.Parse(["--affected-since", "origin/main", "--no-uncommitted"]);
        Assert.Equal("origin/main", since.AffectedSince);
        Assert.False(since.AffectedUncommitted);
        Assert.Null(since.AffectedFiles);
    }

    [Theory]
    [InlineData("--affected-since", "main", "--affected-files", "x")]
    [InlineData("--uncommitted")]
    [InlineData("--affected-since", "main", "--list")]
    [InlineData("--affected-since", "main", "--graph")]
    [InlineData("--affected-files", "no-such-file")]
    public void Parse_RejectsWhatCannotWork(params string[] args) =>
        Assert.Throws<LoomException>(() => RunArguments.Parse(args));

    private async Task<string> GitAsync(string directory, params string[] arguments)
    {
        var output = new System.Text.StringBuilder();
        var exitCode = await ProcessRunner.RunAsync(
            "git",
            ["-c", "user.name=Loom Tests", "-c", "user.email=loom-tests@example.com", "-c", "commit.gpgsign=false", .. arguments],
            directory, NullLogger.Instance, CancellationToken.None, output);
        Assert.Equal(0, exitCode);
        return output.ToString().Trim();
    }

    private void Write(string directory, string file, string text)
    {
        var path = Path.Combine(directory, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // main moves on after the branch splits from it, so a plain diff with main would list "late.cs" too.
    private async Task<string> RepositoryAsync()
    {
        var repository = Path.Combine(_root, "repo");
        Directory.CreateDirectory(repository);
        await GitAsync(repository, "init", "-q", "-b", "main");
        Write(repository, "old/name.cs", "a file long enough to be seen as a rename\n");
        Write(repository, "gone/file.cs", "deleted\n");
        Write(repository, "sub/kept.cs", "kept\n");
        await GitAsync(repository, "add", ".");
        await GitAsync(repository, "commit", "-q", "-m", "first");

        await GitAsync(repository, "checkout", "-q", "-b", "feature");
        Directory.CreateDirectory(Path.Combine(repository, "new"));
        await GitAsync(repository, "mv", "old/name.cs", "new/name.cs");
        await GitAsync(repository, "rm", "-q", "gone/file.cs");
        Write(repository, "sub/café.cs", "added\n");
        await GitAsync(repository, "add", ".");
        await GitAsync(repository, "commit", "-q", "-m", "second");

        await GitAsync(repository, "checkout", "-q", "main");
        Write(repository, "late.cs", "late\n");
        await GitAsync(repository, "add", ".");
        await GitAsync(repository, "commit", "-q", "-m", "third");
        await GitAsync(repository, "checkout", "-q", "feature");
        return repository;
    }

    private static Task<ChangedFiles> SinceAsync(string reference, bool uncommitted, string directory) =>
        ChangedFiles.SinceAsync(reference, uncommitted, directory, SystemProcessRunner.Instance, CancellationToken.None);

    [Fact]
    public async Task Since_ListsWhatTheBranchChanged_FromWhereItSplit()
    {
        var repository = await RepositoryAsync();

        var changes = await SinceAsync("main", uncommitted: false, repository);

        Assert.Equal(["gone/file.cs", "new/name.cs", "old/name.cs", "sub/café.cs"], changes.Files);
        Assert.StartsWith("since main (", changes.Source);
    }

    [Fact]
    public async Task Since_CountsStagedUnstagedAndUntrackedFiles_OnlyWhenAsked()
    {
        var repository = await RepositoryAsync();
        Write(repository, "sub/kept.cs", "edited\n");
        Write(repository, "staged.cs", "staged\n");
        await GitAsync(repository, "add", "staged.cs");
        Write(repository, "untracked/ünew.cs", "untracked\n");
        Write(repository, ".gitignore", "*.log\n");
        Write(repository, "noise.log", "ignored\n");

        var committed = await SinceAsync("main", uncommitted: false, repository);
        var all = await SinceAsync("main", uncommitted: true, repository);

        Assert.Equal([".gitignore", "staged.cs", "sub/kept.cs", "untracked/ünew.cs"], all.Files.Except(committed.Files).Order(StringComparer.Ordinal));
        Assert.Empty(committed.Files.Except(all.Files));
    }

    [Fact]
    public async Task Since_InASubfolder_ListsItsOwnFilesRelativeToIt()
    {
        var repository = await RepositoryAsync();
        Write(repository, "sub/extra.cs", "untracked\n");

        Assert.Equal(["café.cs", "extra.cs"], (await SinceAsync("main", uncommitted: true, Path.Combine(repository, "sub"))).Files);
    }

    [Fact]
    public async Task Since_RunsTheAffectedTargets_AndInCiLeavesOutUncommittedChanges()
    {
        var repository = await RepositoryAsync();
        Write(repository, "sub/kept.cs", "edited\n");
        var workflow = new Workflow("test")
            .Target("new", t => t.Paths("new/**").Step("new", _ => Record("new")))
            .Target("late", t => t.Paths("late.cs").Step("late", _ => Record("late")))
            .Target("kept", t => t.Paths("sub/kept.cs").Step("kept", _ => Record("kept")))
            .Target("all", t => t.DependsOn("new", "late", "kept"))
            .DefaultTarget("all");
        var options = RunArguments.Parse(["--affected-since", "main", "--working-directory", repository]);

        Assert.Equal(["kept", "new"], await Ran(workflow, options));

        Environment.SetEnvironmentVariable("TF_BUILD", "True");
        try
        {
            Assert.Equal(["new"], await Ran(workflow, options with { Ci = CiSystem.None }));
            Assert.Equal(["kept", "new"], await Ran(workflow, options with { Ci = CiSystem.None, AffectedUncommitted = true }));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TF_BUILD", null);
        }
    }

    [Fact]
    public async Task Since_AnUnknownRef_AShallowClone_AndNoRepository_AreClearErrors()
    {
        var repository = await RepositoryAsync();
        var workflow = new Workflow("test").Target("x", t => t.Paths("x").Step("x", _ => Record("x")));
        RunArguments Since(string reference, string directory) => new() { AffectedSince = reference, WorkingDirectory = directory };

        Assert.Contains("git doesn't know 'nope'", await Fails(workflow, Since("nope", repository)));
        Assert.Contains("expects a branch, tag or commit", await Fails(workflow, Since("--output=x", repository)));

        var shallow = Path.Combine(_root, "shallow");
        await GitAsync(_root, "clone", "-q", "--depth", "1", "--no-single-branch", new Uri(repository).AbsoluteUri, shallow);
        Assert.Contains("fetch-depth: 0", await Fails(workflow, Since("origin/main", shallow)));

        // Stops git looking for a repository above the temp folder.
        var plain = Directory.CreateDirectory(Path.Combine(_root, "plain")).FullName;
        var git = new FakeProcessRunner().RespondToAll(exitCode: 128, error: "fatal: not a git repository");
        Assert.Contains("needs a git repository", await Fails(workflow.WithProcessRunner(git), Since("main", plain)));
    }

    private sealed class RecordTask : ITask
    {
        public string Name => "record";

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
