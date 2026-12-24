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

    [Theory]
    [InlineData("apps/web/a.ts", "web")]
    [InlineData("apps/web/a.css", "")]
    public async Task Paths_CanUseBraces(string file, string expected)
    {
        var workflow = new Workflow("test").Target("web", t => t.Paths("apps/**/*.{js,ts}").Step("web", _ => Record("web")));

        Assert.Equal(expected, string.Join(",", await Ran(workflow, Changed(file))));
    }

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
    [InlineData("--affected", "--affected-since", "main")]
    [InlineData("--affected", "--affected-files", "x")]
    [InlineData("--affected", "--graph")]
    [InlineData("--affected-since", "main", "--graph")]
    [InlineData("--affected-files", "no-such-file")]
    public void Parse_RejectsWhatCannotWork(params string[] args) =>
        Assert.Throws<LoomException>(() => RunArguments.Parse(args));

    private async Task<JsonElement[]> ListedAsync(Workflow workflow, RunArguments options)
    {
        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(options with { List = true, Json = true }, null)));
        Assert.Empty(_ran);
        using var json = JsonDocument.Parse(output);
        return [.. json.RootElement.GetProperty("targets").EnumerateArray().Select(target => target.Clone())];
    }

    private static string[] Names(IEnumerable<JsonElement> targets) => [.. targets.Select(target => target.GetProperty("name").GetString()!).Order()];

    [Fact]
    public async Task ListJson_HasTheTargetsThatWouldRun_AndWhichOnlyRunForAnother()
    {
        var targets = await ListedAsync(Monorepo(), Changed("apps/web/a.ts"));

        Assert.Equal(["all", "restore", "web"], Names(targets));
        Assert.Equal(["restore"], Names(targets.Where(target => !target.GetProperty("affected").GetBoolean())));
        Assert.Equal("apps/web/a.ts changed", targets.Single(target => target.GetProperty("name").GetString() == "web").GetProperty("reason").GetString());

        Assert.Empty(await ListedAsync(Monorepo(), Changed("docs/a.md")));
        Assert.Equal(["api"], Names(await ListedAsync(Monorepo(), Changed("libs/core/a.cs") with { Target = "api", Skip = ["lib"] })));
        Assert.All(await ListedAsync(Monorepo(), new RunArguments()), target => Assert.False(target.TryGetProperty("affected", out _)));
    }

    [Fact]
    public async Task ListJson_RedactsASecretInAReason_ButNotInATargetsName()
    {
        var workflow = new Workflow("test").WithSecret("s", "hidden")
            .Target("hidden", t => t.Paths("$(s)/**").Step("x", _ => Record("x")));

        var target = Assert.Single(await ListedAsync(workflow, Changed("hidden/a")));

        Assert.Equal("hidden", target.GetProperty("name").GetString());
        Assert.Equal("***/a changed", target.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task ATargetBothNeededAndRequested_IsAffected_WhateverTheOrder()
    {
        foreach (var requested in (string[][])[["restore", "web"], ["web", "restore"]])
        {
            var targets = await ListedAsync(Monorepo(), Changed("apps/web/a.ts") with { Targets = requested });
            Assert.All(targets, target => Assert.True(target.GetProperty("affected").GetBoolean()));
        }
    }

    [Fact]
    public async Task List_NeedsNoParameters_AndSaysWhatItWasWorkedOutFrom()
    {
        var workflow = Monorepo().WithParameter("required");

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(Changed("apps/web/a.ts") with { List = true }, null)));

        Assert.Contains("Targets that would run, for 1 changed file(s) given with --affected-files:", output);
        Assert.Contains("  web", output);
        Assert.DoesNotContain("  api", output);
        Assert.Contains("required", output);
    }

    private static async Task WithEnvironmentAsync(Dictionary<string, string> variables, Func<Task> action)
    {
        foreach (var (name, value) in variables)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        try
        {
            await action();
        }
        finally
        {
            foreach (var name in variables.Keys)
            {
                Environment.SetEnvironmentVariable(name, null);
            }
        }
    }

    [Theory]
    [InlineData("TF_BUILD", "SYSTEM_PULLREQUEST_TARGETBRANCH", "refs/heads/release/1.0", "origin/release/1.0")]
    [InlineData("TF_BUILD", "SYSTEM_PULLREQUEST_TARGETBRANCH", "main", "origin/main")]
    [InlineData("GITHUB_ACTIONS", "GITHUB_BASE_REF", "main", "origin/main")]
    [InlineData("GITHUB_ACTIONS", "GITHUB_BASE_REF", "", null)]
    [InlineData("GITHUB_ACTIONS", "SYSTEM_PULLREQUEST_TARGETBRANCH", "main", null)]
    public Task ThePullRequestsTarget_ComesFromTheCiSystem(string system, string variable, string branch, string? expected) =>
        WithEnvironmentAsync(new() { [system] = "true", [variable] = branch }, () =>
        {
            Assert.Equal(expected, CiEnvironment.PullRequestTarget());
            return Task.CompletedTask;
        });

    [Fact]
    public async Task Affected_ComparesWithThePullRequestsTarget_AndIsAnErrorElsewhere()
    {
        var repository = await RepositoryAsync();
        await GitAsync(repository, "update-ref", "refs/remotes/origin/main", "main");
        var workflow = new Workflow("test")
            .Target("new", t => t.Paths("new/**").Step("new", _ => Record("new")))
            .Target("late", t => t.Paths("late.cs").Step("late", _ => Record("late")))
            .Target("all", t => t.DependsOn("new", "late"))
            .DefaultTarget("all");
        var options = RunArguments.Parse(["--affected", "--ci", "none", "--working-directory", repository]);

        await WithEnvironmentAsync(new() { ["GITHUB_ACTIONS"] = "true", ["GITHUB_BASE_REF"] = "main" }, async () =>
            Assert.Equal(["new"], await Ran(workflow, options)));

        _ran.Clear();
        Assert.Contains("--affected-since origin/main", await Fails(workflow, options));
    }

    [Theory]
    [InlineData("global.json")]
    [InlineData("eng/deep/versions.props")]
    public async Task AFileThatAffectsEverything_RunsEveryTarget(string file)
    {
        var workflow = Monorepo().WithVariable("eng", "eng").AffectsEverything("global.json", "$(eng)/**", "!eng/*.md");

        Assert.Equal(["api", "lib", "restore", "web"], await Ran(workflow, Changed(file)));
        Assert.Empty(await Ran(workflow, Changed("eng/readme.md", "docs/a.md")));

        var output = await ConsoleCapture.CaptureAsync(() => workflow.RunAsync(Changed(file) with { DryRun = true }, null));
        Assert.Contains($"[lib] runs: {file} changed, which affects everything", output);
    }

    [Fact]
    public void AffectsEverything_NeedsAPatternThatIsNotAnExclude()
    {
        Assert.Throws<LoomException>(() => new Workflow("test").AffectsEverything("!docs/**"));
        Assert.Throws<LoomException>(() => new Workflow("test").AffectsEverything(""));
        Write(_root, "x.loom.json", """{ "affectsEverything": [ "!docs/**" ], "targets": { "x": {} } }""");
        Assert.Contains("'affectsEverything'", Assert.Throws<LoomException>(() => LoomProjectLoader.Load(Path.Combine(_root, "x.loom.json"))).Message);
    }

    // The main file includes a project's own file, in its folder, and a shared one beside the repository.
    private Workflow WithIncludes()
    {
        const string Step = """ "steps": [ { "task": "record" } ] """;
        Write(_root, "shared.loom.json", $$"""{ "targets": { "shared": { {{Step}} } } }""");
        Write(_root, "app/apps/web/web.loom.json", $$"""
            { "targets": {
              "web": { {{Step}} },
              "web-docs": { "paths": [ "docs/**" ], {{Step}} },
              "web-all": { "dependsOn": [ "web", "web-docs" ] } } }
            """);
        Write(_root, "app/build.loom.json", """
            { "include": [ "apps/web/web.loom.json", "../shared.loom.json" ], "affectsEverything": [ "global.json" ],
              "targets": { "all": { "dependsOn": [ "web-all", "shared" ] } }, "defaultTarget": "all" }
            """);
        return Workflow.FromProject(LoomProjectLoader.Load(Path.Combine(_root, "app/build.loom.json")), new TaskRegistry([new RecordTask()]));
    }

    private Task<string> DryRunIncludes(params string[] files) => ConsoleCapture.CaptureAsync(
        () => WithIncludes().RunAsync(new RunArguments { WorkingDirectory = Path.Combine(_root, "app"), AffectedFiles = files, DryRun = true }, null));

    [Fact]
    public async Task ATargetInAnIncludedFile_IsAboutThatFilesFolder_WhenItIsASubfolder()
    {
        var output = await DryRunIncludes("apps/web/index.ts");
        Assert.Contains("[web] runs: apps/web/index.ts changed", output);
        Assert.Contains("[web-docs] not affected: no changed file matches docs/**", output);

        output = await DryRunIncludes("src/a.cs");
        Assert.Contains("[web] not affected: no changed file is in apps/web, the folder of the file that defines it", output);
        Assert.Contains("[web-all] not affected: nothing it depends on is affected", output);

        // A shared file's folder says nothing about its targets.
        Assert.Contains("[shared] runs: it doesn't say which files it's about", output);
    }

    [Theory]
    [InlineData("build.loom.json")]
    [InlineData("apps/web/web.loom.json")]
    [InlineData("../shared.loom.json")]
    [InlineData("global.json")]
    public async Task TheProjectFileAndItsIncludes_AffectEverything(string file) =>
        Assert.Contains($"[web-docs] runs: {file} changed, which affects everything", await DryRunIncludes(file));

    // App -> Core -> Base, in folders that share the start of their names with others.
    private Workflow Projects(params string[] paths)
    {
        Write(_root, "repo/src/App/App.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><ProjectReference Include="..\Core\Core.csproj" /></ItemGroup></Project>""");
        Write(_root, "repo/src/Core/Core.csproj", """
            <Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003"><ItemGroup>
              <ProjectReference Include="$(MSBuildThisFileDirectory)../../../Base/Base.csproj; ../App/App.csproj" />
              <ProjectReference Include="$(Elsewhere)/Other.csproj" />
            </ItemGroup></Project>
            """);
        Write(_root, "Base/Base.csproj", "<Project />");
        return new Workflow("test").WithVariable("name", "App").Target("app", t => t.Project("src/$(name)/$(name).csproj").Paths(paths).Step("app", _ => Record("app")));
    }

    [Theory]
    [InlineData("src/App/Program.cs", true)]
    [InlineData("src/Core/deep/a.cs", true)]
    [InlineData("../Base/a.cs", true)]
    [InlineData("src/App.Tests/a.cs", false)]
    [InlineData("src/a.cs", false)]
    public async Task AProject_CoversItsFolderAndThoseOfTheProjectsItReferences(string file, bool runs)
    {
        var logger = new CapturingLogger();
        var ran = await Ran(Projects(), new RunArguments { WorkingDirectory = Path.Combine(_root, "repo"), AffectedFiles = [file] }, logger);

        Assert.Equal(runs ? ["app"] : [], ran);
        Assert.Contains(logger.Messages, message => message.Contains("'Core.csproj' references '$(Elsewhere)/Other.csproj'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AProjectWithPaths_EitherCounts_AndExcludesApplyToBoth()
    {
        RunArguments With(string file) => new() { WorkingDirectory = Path.Combine(_root, "repo"), AffectedFiles = [file] };

        Assert.Equal(["app"], await Ran(Projects("eng/**"), With("eng/a")));
        Assert.Equal(["app"], await Ran(Projects("eng/**"), With("src/Core/a.cs")));
        Assert.Empty(await Ran(Projects("!**/*.md"), With("src/Core/a.md")));
        Assert.Empty(await Ran(Projects("!**/*.md"), With("other/a.cs")));
        Assert.Equal(["app"], await Ran(Projects("!**/*.md"), With("src/Core/a.cs")));
    }

    [Theory]
    [InlineData("nope.csproj", null, "project file not found")]
    [InlineData("App.slnx", "<Solution />", "is a solution")]
    [InlineData("Bad.csproj", "<Project>", "can't read the project")]
    public async Task AProjectThatCannotBeRead_IsAnErrorNamingTheTarget(string file, string? content, string expected)
    {
        if (content is not null)
        {
            Write(_root, file, content);
        }

        var output = await Fails(new Workflow("test").Target("x", t => t.Project(file).Step("x", _ => Record("x"))), Changed("a"));

        Assert.Contains("Target 'x': project: ", output);
        Assert.Contains(expected, output);
    }

    [Fact]
    public async Task InJson_AProjectIsRead()
    {
        Projects();
        Write(_root, "repo/build.loom.json", """
            { "targets": { "t": { "matrix": { "p": [ "App", "Core" ] }, "project": "src/$(matrix.p)/$(matrix.p).csproj", "steps": [ { "task": "record" } ] } } }
            """);
        Write(_root, "repo/src/Core/Core.csproj", "<Project />");
        var workflow = Workflow.FromProject(LoomProjectLoader.Load(Path.Combine(_root, "repo/build.loom.json")), new TaskRegistry([new RecordTask()]));

        var output = await ConsoleCapture.CaptureAsync(() => workflow.RunAsync(
            new RunArguments { WorkingDirectory = Path.Combine(_root, "repo"), AffectedFiles = ["src/App/a.cs"], Target = "t", DryRun = true }, null));

        Assert.Contains("[t-App] runs", output);
        Assert.Contains("[t-Core] not affected: no changed file is in the folder of src/Core/Core.csproj or a project it references", output);
    }

    [Fact]
    public async Task Since_InAFolderWithANonAsciiName_ListsFilesRelativeToIt()
    {
        var repository = await RepositoryAsync();
        Write(repository, "sub/çafé/new.cs", "untracked\n");

        var changes = await SinceAsync("main", uncommitted: true, Path.Combine(repository, "sub", "çafé"));

        Assert.Equal(["new.cs"], changes.InWorkingDirectory);
        Assert.Contains("../café.cs", changes.Files);
    }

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
    public async Task Since_InASubfolder_ListsFilesRelativeToIt_WithThoseOutsideIt()
    {
        var repository = await RepositoryAsync();
        Write(repository, "sub/extra.cs", "untracked\n");

        Write(repository, "top.cs", "untracked\n");
        var changes = await SinceAsync("main", uncommitted: true, Path.Combine(repository, "sub"));

        Assert.Equal(["café.cs", "extra.cs"], changes.InWorkingDirectory);
        Assert.Equal(["../gone/file.cs", "../new/name.cs", "../old/name.cs", "../top.cs", "café.cs", "extra.cs"], changes.Files);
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
