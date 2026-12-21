using Loom.Core;

namespace Loom.Cli.Tests;

public class CommandLineParserTests
{
    [Fact]
    public void ParseRun_ReadsEveryOption()
    {
        var options = CommandLineParser.ParseRun(
        [
            "--environment", "staging", "demo.loom.json", "--set", "a=b=c", "--step", "exec", "--target", "build", "--working-directory", "sub",
            "--verbose", "--dry-run", "--no-ado", "--fail-fast", "--plugins", "p1", "--plugins", "p2",
        ]);

        Assert.Equal("demo.loom.json", options.ProjectFile);
        Assert.Equal("staging", options.Run.VariableOverrides["environment"]);
        Assert.Equal("b=c", options.Run.VariableOverrides["a"]);
        Assert.Equal("exec", options.Run.OnlyStep);
        Assert.Equal("build", options.Run.Target);
        Assert.Equal(Path.GetFullPath("sub"), options.Run.WorkingDirectory);
        Assert.True(options.Run.Verbose);
        Assert.True(options.Run.DryRun);
        Assert.Equal(CiSystem.None, options.Run.Ci);
        Assert.False(options.Run.ContinueOnError);
        Assert.Equal(["p1", "p2"], options.PluginDirectories);
    }

    [Fact]
    public void ParseRun_AllowsHelpWithoutAProjectFile_AndReadsList()
    {
        var help = CommandLineParser.ParseRun(["--help"]);
        Assert.True(help.Run.Help);
        Assert.Null(help.ProjectFile);

        var list = CommandLineParser.ParseRun(["demo.loom.json", "--list"]);
        Assert.True(list.Run.List);
        Assert.False(list.Run.Help);
    }

    [Fact]
    public void ParseRun_HasSensibleDefaults()
    {
        var options = CommandLineParser.ParseRun(["demo.loom.json"]);

        Assert.Null(options.Run.WorkingDirectory);
        Assert.Null(options.Run.OnlyStep);
        Assert.Null(options.Run.Target);
        Assert.Null(options.Run.Ci);
        Assert.Null(options.Run.ContinueOnError);
        Assert.False(options.Run.DryRun);
        Assert.Empty(options.Run.VariableOverrides);
    }

    [Fact]
    public void ParseRun_ExplainsThatTaskWasReplaced() =>
        Assert.Contains("--step", Assert.Throws<LoomException>(() => CommandLineParser.ParseRun(["a.json", "--task", "exec"])).Message);

    [Theory]
    [InlineData()]
    [InlineData("a.json", "b.json")]
    [InlineData("a.json", "--plugins")]
    [InlineData("a.json", "--unknown")]
    [InlineData("a.json", "--set")]
    [InlineData("a.json", "--set", "novalue")]
    [InlineData("a.json", "--set", "=value")]
    public void ParseRun_ThrowsForBadArguments(params string[] args) =>
        Assert.Throws<LoomException>(() => CommandLineParser.ParseRun(args));
}
