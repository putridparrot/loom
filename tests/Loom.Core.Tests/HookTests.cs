using System.Text.Json;
using Loom.Testing;

namespace Loom.Core.Tests;

/// <summary><c>.Hook(...)</c> and <c>--hook</c>. How git runs them is in Loom.Cli.Tests.</summary>
public sealed class HookTests
{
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
