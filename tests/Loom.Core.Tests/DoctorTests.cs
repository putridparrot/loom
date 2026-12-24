using System.Text.Json;
using Loom.Testing;

namespace Loom.Core.Tests;

/// <summary><c>--doctor</c>: what a run needs that this machine may not have.</summary>
public sealed class DoctorTests : IDisposable
{
    private const string Missing = "loom-test-no-such-program";
    private readonly string _directory = Directory.CreateTempSubdirectory("loom-doctor-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task AProgramThatIsThere_IsOk_AndOneThatIsNot_Fails()
    {
        var (exitCode, output) = await DoctorAsync(NewWorkflow().Target("build", t => t
            .Step("found", new ProgramTask("dotnet"))
            .Step("missing", new ProgramTask(Missing))));

        Assert.Equal(1, exitCode);
        Assert.Contains("can run target 'build'", output);
        Assert.Matches(@"ok +\.NET SDK +10\.0\.100", output);
        Assert.Matches($@"FAIL +{Missing} +not found; needed by 'build'", output);
        Assert.Contains("Found 1 problem.", output);
    }

    [Fact]
    public async Task WhatOnlyOtherTargetsNeed_IsAWarning_UntilYouAskAboutThem()
    {
        var workflow = NewWorkflow()
            .WithParameter("key", fromEnvironment: "LOOM_TEST_NOT_SET")
            .Target("build", t => t.Step("build", new RecordingTask("build")))
            .Target("deploy", t => t.DependsOn("build").Requires("key").Step("deploy", new ProgramTask(Missing)))
            .DefaultTarget("build");

        var (exitCode, output) = await DoctorAsync(workflow);
        Assert.Equal(0, exitCode);
        Assert.Matches($@"warn +{Missing} +not found; only 'deploy' would use it", output);
        Assert.Matches("warn +key +this parameter has no value; only 'deploy' would use it", output);
        Assert.Contains("No problems found, 2 warnings.", output);

        (exitCode, output) = await DoctorAsync(workflow, "--target", "deploy");
        Assert.Equal(1, exitCode);
        Assert.Matches($"FAIL +{Missing}", output);
        Assert.Matches("FAIL +key", output);
        Assert.Contains("Use --set key=<value>, or set the environment variable LOOM_TEST_NOT_SET.", output);

        (_, output) = await DoctorAsync(workflow, "--target", "deploy", "--set", "key=1");
        Assert.Matches("ok +parameters +1 with a value: key", output);

        // Asked about one target, it leaves the others out.
        (_, output) = await DoctorAsync(workflow, "--target", "build");
        Assert.DoesNotContain(Missing, output);
    }

    [Fact]
    public async Task WithoutADefaultTarget_ItIsAboutEveryTarget()
    {
        var (exitCode, output) = await DoctorAsync(NewWorkflow()
            .Target("a", t => t.Step("a", new RecordingTask("a")))
            .Target("b", t => t.Step("b", new ProgramTask(Missing))));

        Assert.Equal(1, exitCode);
        Assert.Contains("can run every target", output);
    }

    [Fact]
    public async Task AStepOrTargetWithACondition_OnlyWarns()
    {
        var (exitCode, output) = await DoctorAsync(NewWorkflow()
            .Target("step", t => t.Step("step", new ProgramTask(Missing + "1"), when: _ => true))
            .Target("target", t => t.When(_ => false).Step("target", new ProgramTask(Missing + "2"))));

        Assert.Equal(0, exitCode);
        Assert.Matches($"warn +{Missing}1 .*only 'step' would use it, if a condition holds", output);
        Assert.Matches($"warn +{Missing}2 .*only 'target' would use it, if a condition holds", output);
    }

    [Fact]
    public async Task FinallySteps_AreAlwaysNeeded()
    {
        var (exitCode, output) = await DoctorAsync(NewWorkflow().Step("a", new RecordingTask("a")).Finally(f => f.Step("tidy", new ProgramTask(Missing))));

        Assert.Equal(1, exitCode);
        Assert.Contains("needed by the workflow's finally steps", output);
    }

    [Fact]
    public async Task VariablesInACommand_AreExpanded_AndWhatCannotBeKnownIsSaid()
    {
        var (exitCode, output) = await DoctorAsync(NewWorkflow()
            .WithVariable("tool", Missing)
            .Target("build", t => t
                .Step("known", new ProgramTask("$(tool)"))
                .Step("later", new ProgramTask("$(from_a_step)"))
                .Step("inline", _ => { })));

        Assert.Equal(1, exitCode);
        Assert.Matches($"FAIL +{Missing} ", output);
        Assert.Contains("'$(from_a_step)', which the step 'later' (build) runs", output);
        Assert.Contains("what the inline step 'inline' (build) runs", output);
    }

    [Fact]
    public async Task APathThatIsNotThere_OnlyWarns_AsAStepMayMakeIt()
    {
        var (exitCode, output) = await DoctorAsync(NewWorkflow().Step("run", new ProgramTask("./made/by/a-step")));

        Assert.Equal(0, exitCode);
        Assert.Matches("warn +./made/by/a-step +isn't there now", output);
    }

    [Fact]
    public async Task AGlobalJsonThatCannotBeMet_Fails_NamingTheSdk()
    {
        File.WriteAllText(Path.Combine(_directory, "global.json"), """{ "sdk": { "version": "99.0.100" } } // a comment""");
        var dotnet = new FakeProcessRunner()
            .RespondWhenArgument("--version", exitCode: 145)
            .RespondWhenArgument("--list-sdks", output: "8.0.100 [/sdk]\n10.0.100 [/sdk]");

        var (exitCode, output) = await DoctorAsync(NewWorkflow().WithProcessRunner(dotnet).Step("build", new ProgramTask("dotnet")));

        Assert.Equal(1, exitCode);
        Assert.Contains("global.json asks for 99.0.100, and none of those installed will do: 8.0.100, 10.0.100", output);
        Assert.Contains("Install SDK 99.0.100: https://dotnet.microsoft.com/download", output);
    }

    [Fact]
    public async Task AnSdkTooOldForACSharpWorkflow_Fails()
    {
        var check = await DotNetSdk.CheckAsync(_directory, new FakeProcessRunner().RespondWhenArgument("--version", output: "8.0.404"), minimum: 10, CancellationToken.None);

        Assert.Equal(DoctorStatus.Fail, check.Status);
        Assert.Contains("a C# workflow needs 10 or later", check.Message);
    }

    [Theory]
    [InlineData(1, "", "warn +git hooks +not installed in this clone: pre-commit")]
    [InlineData(0, ".husky", "warn +git hooks +git takes its hooks from '.husky'")]
    [InlineData(128, "", "warn +git hooks +this isn't a git repository")]
    public async Task GitHooks_AreCheckedButNeverAFailure(int gitExitCode, string hooksPath, string expected)
    {
        Directory.CreateDirectory(Path.Combine(_directory, ".git"));
        var file = Path.Combine(_directory, "x.loom.json");
        var workflow = new Workflow("test").Target("build", t => t.Step("build", new RecordingTask("build")))
            .Hook("pre-commit", "build")
            .DefinedIn([file])
            .WithProcessRunner(new FakeProcessRunner().RespondToProgram("git", gitExitCode, hooksPath));

        var (exitCode, output) = await DoctorAsync(workflow);
        Assert.Equal(0, exitCode);
        Assert.Matches(expected, output);
    }

    [Fact]
    public async Task GitHooks_ThatAreInstalled_AreOk()
    {
        Directory.CreateDirectory(Path.Combine(_directory, ".git"));
        Directory.CreateDirectory(Path.Combine(_directory, ".loom", "hooks"));
        File.WriteAllText(Path.Combine(_directory, ".loom", "hooks", "pre-commit"), "loom hooks run pre-commit 'x.loom.json' -- \"$@\"");
        var (_, output) = await DoctorAsync(NewWorkflow().Target("build", t => t.Step("build", new RecordingTask("build")))
            .Hook("pre-commit", "build")
            .DefinedIn([Path.Combine(_directory, "x.loom.json")])
            .WithProcessRunner(new FakeProcessRunner().RespondToProgram("git", 0, ".loom/hooks")));

        Assert.Matches("ok +git hooks +installed: pre-commit", output);
    }

    [Theory]
    [InlineData("0.0.1", "update the tool: dotnet tool update --global LoomRunner.Cli")]
    [InlineData("999.0.0", "change the workflow's #:package lines to 999.0.0")]
    public async Task ACSharpWorkflowOnAnotherVersionThanTheTool_IsAWarning(string cli, string fix)
    {
        Environment.SetEnvironmentVariable(LoomVersion.CliVariable, cli);
        try
        {
            var (exitCode, output) = await DoctorAsync(NewWorkflow().Step("a", new RecordingTask("a")).DefinedIn(["x.loom.cs"]));

            Assert.Equal(0, exitCode);
            Assert.Matches($"warn +Loom +the workflow uses .*, and this 'loom' is {cli}", output);
            Assert.Contains(fix, output);
        }
        finally
        {
            Environment.SetEnvironmentVariable(LoomVersion.CliVariable, null);
        }
    }

    [Fact]
    public async Task ABadEnvironmentFile_IsReportedWithTheRest()
    {
        File.WriteAllText(Path.Combine(_directory, "loom.dev.json"), "{ not json");
        var (exitCode, output) = await DoctorAsync(NewWorkflow().Step("a", new ProgramTask(Missing)), "--environment", "dev");

        Assert.Equal(1, exitCode);
        Assert.Matches("FAIL +environment", output);
        Assert.Matches($"FAIL +{Missing}", output);
    }

    [Fact]
    public async Task Json_HasEachCheck_AndRedactsSecrets()
    {
        var (exitCode, output) = await DoctorAsync(
            NewWorkflow().WithSecret("tool", "loom-hidden-program").Step("a", new ProgramTask("$(tool)")).Step("inline", _ => { }), "--json");

        Assert.Equal(1, exitCode);
        Assert.DoesNotContain("loom-hidden-program", output);
        using var json = JsonDocument.Parse(output);
        Assert.False(json.RootElement.GetProperty("ok").GetBoolean());
        var check = json.RootElement.GetProperty("checks")[0];
        Assert.Equal("***", check.GetProperty("name").GetString());
        Assert.Equal("fail", check.GetProperty("status").GetString());
        Assert.Contains("PATH", check.GetProperty("fix").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("notChecked").GetArrayLength());
    }

    [Theory]
    [InlineData("--list")]
    [InlineData("--dry-run")]
    [InlineData("--affected-since", "main")]
    [InlineData("--step", "x")]
    public void Doctor_CannotBeCombinedWithOtherWaysOfNotRunning(params string[] other) =>
        Assert.Contains("--doctor can't be combined", Assert.Throws<LoomException>(() => RunArguments.Parse(["--doctor", .. other])).Message);

    [Fact]
    public async Task ADryRun_SaysWhatIsNotHere_WithoutFailing()
    {
        var workflow = new Workflow("test").Step("a", new ProgramTask(Missing)).Step("b", new ProgramTask("dotnet"));
        var exitCode = -1;
        var output = await ConsoleCapture.CaptureAsync(async () => exitCode = await workflow.RunAsync(["--dry-run"]));

        Assert.Equal(0, exitCode);
        Assert.Contains($"{Missing}, which [default] would run.", output);
        Assert.DoesNotContain("dotnet, which", output);
    }

    [Fact]
    public void Locate_FindsWhatCanBeStarted()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        File.WriteAllText(Path.Combine(_directory, "loom-plain"), "not a program");
        var tool = Path.Combine(_directory, OperatingSystem.IsWindows() ? "loom-tool.cmd" : "loom-tool");
        File.WriteAllText(tool, "");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        Environment.SetEnvironmentVariable("PATH", $"{_directory}{Path.PathSeparator}{path}");
        try
        {
            Assert.Equal(tool, Programs.Locate("loom-tool"));
            Assert.Null(Programs.Locate("loom-plain"));
            Assert.NotNull(Programs.Locate("dotnet"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
        }
    }

    // Whichever SDK this machine has isn't these tests' business.
    private static Workflow NewWorkflow() => new Workflow("test").WithProcessRunner(new FakeProcessRunner().RespondWhenArgument("--version", output: "10.0.100"));

    private async Task<(int ExitCode, string Output)> DoctorAsync(Workflow workflow, params string[] args)
    {
        var exitCode = -1;
        var output = await ConsoleCapture.CaptureAsync(async () => exitCode = await workflow.RunAsync(["--doctor", "--working-directory", _directory, .. args]));
        return (exitCode, output);
    }

    private sealed class ProgramTask(string program) : ITask, IRunsPrograms
    {
        public string Name => "program";

        public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => [program];

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => throw new InvalidOperationException("Doctor doesn't run anything.");
    }
}
