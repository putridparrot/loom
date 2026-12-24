using System.Text.Json;
using Loom.Testing;
using Microsoft.Extensions.Logging;

namespace Loom.Core.Tests;

/// <summary><c>.Hook(...)</c> and <c>--hook</c>. How git runs them is in Loom.Cli.Tests.</summary>
public sealed class HookTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("loom-hook-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private sealed class ListTask : ITask
    {
        public string Name => "list";

        public IReadOnlyList<InputString>? Files { get; init; }

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
        {
            var options = new TaskOptions(context, "files", "name");
            context.Workflow.Logger.LogInformation("files: {Files}", string.Join(", ", options.GetList("files", Files)));
            options.GetOptional("name", default);
            return Task.CompletedTask;
        }
    }

    private readonly List<string> _ran = [];

    private Workflow Workflow(FakeProcessRunner git) => new Workflow("test")
        .Target("web", t => t.Paths("web/**").Step("web", _ => _ran.Add("web")))
        .Target("api", t => t.Paths("api/**").Step("api", _ => _ran.Add("api")))
        .Hook("pre-commit", "web")
        .Hook("post-checkout", "web", "api")
        .WithProcessRunner(git);

    [Theory]
    [InlineData("web/a.js", "web")]
    [InlineData("api/a.cs", "")]
    public async Task AHook_RunsOnlyItsOwnTargets_AndOnlyIfItsFilesAffectThem(string staged, string expected)
    {
        var git = new FakeProcessRunner().RespondWhenArgument("--cached", output: staged);

        Assert.Equal(0, await Workflow(git).RunAsync(RunArguments.Parse(["--hook", "pre-commit"]), new CapturingLogger()));

        Assert.Equal(expected, string.Join(",", _ran));
    }

    [Fact]
    public async Task AHookThatIsNotAboutFiles_RunsAllItsTargets()
    {
        Assert.Equal(0, await Workflow(new FakeProcessRunner()).RunAsync(RunArguments.Parse(["--hook", "post-checkout"]), new CapturingLogger()));

        Assert.Equal(["api", "web"], _ran.Order());
    }

    [Theory]
    [InlineData("--set", "x=y", "Loom sets it in a git hook")]
    [InlineData("--set", "hook.files=.", "")]
    public async Task HookFiles_OutsideAHook_AreYourOwnValue_OrAClearError(string option, string value, string error)
    {
        var git = new FakeProcessRunner();
        var logger = new CapturingLogger();
        var workflow = new Workflow("test").WithProcessRunner(git)
            .Target("format", t => t.Step("format", new ListTask(), s => s.Input("files", ["$(hook.files)"])));

        var exitCode = await workflow.RunAsync(RunArguments.Parse([option, value]), logger);

        Assert.Equal(error.Length == 0 ? 0 : 1, exitCode);
        Assert.Contains(error.Length == 0 ? "files: ." : error, string.Join("\n", logger.Messages));
    }

    [Fact]
    public async Task HookFiles_WhereOneValueIsExpected_IsAnError()
    {
        var logger = new CapturingLogger();
        File.WriteAllText(Path.Combine(_directory, "a.js"), "");
        var workflow = new Workflow("test").WithProcessRunner(new FakeProcessRunner().RespondWhenArgument("--cached", output: "a.js"))
            .Target("format", t => t.Step("format", new ListTask(), s => s.Input("name", "$(hook.files)")))
            .Hook("pre-commit", "format");

        Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse(["--hook", "pre-commit", "--working-directory", _directory]), logger));

        Assert.Contains("takes one value, but $(hook.files) is a list", string.Join("\n", logger.Messages));
    }

    [Fact]
    public async Task HookFiles_InATasksOwnProperty_AndForAnInlineStep()
    {
        IReadOnlyList<string>? inline = null;
        var logger = new CapturingLogger();
        File.WriteAllText(Path.Combine(_directory, "a.js"), "");
        var workflow = new Workflow("test").WithProcessRunner(new FakeProcessRunner().RespondWhenArgument("--cached", output: "a.js\ngone.js"))
            .Target("format", t => t
                .Step("format", new ListTask { Files = ["--check", "$(hook.files)"] })
                .Step("inline", context => inline = context.HookFiles))
            .Hook("pre-commit", ["format"], restage: false);

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse(["--hook", "pre-commit", "--verbose", "--working-directory", _directory]), logger));

        Assert.Contains("files: --check, a.js", string.Join("\n", logger.Messages));
        Assert.Equal(["a.js"], inline);
    }

    [Fact]
    public void OnlyPreCommit_CanRestage() =>
        Assert.Contains("Only the pre-commit hook can restage", Assert.Throws<LoomException>(() => new Workflow("x").Hook("pre-push", ["a"], restage: true)).Message);

    [Fact]
    public void Hook_RejectsWhatWouldNeverRun()
    {
        Assert.Contains("'precommit' isn't a git hook", Assert.Throws<LoomException>(() => new Workflow("x").Hook("precommit", "a")).Message);
        Assert.Contains("needs the names of the targets", Assert.Throws<LoomException>(() => new Workflow("x").Hook("pre-commit")).Message);
        Assert.Contains("already defined", Assert.Throws<LoomException>(() => new Workflow("x").Hook("pre-commit", "a").Hook("pre-commit", "b")).Message);
    }

    [Theory]
    [InlineData("--target", "web")]
    [InlineData("--affected-since", "main")]
    [InlineData("--list")]
    public void TheHookOption_ChoosesTheTargetsItself(params string[] other) =>
        Assert.Contains("--hook chooses the targets", Assert.Throws<LoomException>(() => RunArguments.Parse(["--hook", "pre-commit", .. other])).Message);

    [Fact]
    public async Task TheJsonList_HasTheHooks()
    {
        var output = await ConsoleCapture.CaptureAsync(() => Workflow(new FakeProcessRunner()).RunAsync(RunArguments.Parse(["--list", "--json"]), new CapturingLogger()));

        using var json = JsonDocument.Parse(output);
        var hook = json.RootElement.GetProperty("hooks")[0];
        Assert.Equal("pre-commit", hook.GetProperty("name").GetString());
        Assert.Equal("web", hook.GetProperty("targets")[0].GetString());
    }
}
