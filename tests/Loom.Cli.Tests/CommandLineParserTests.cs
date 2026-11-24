using Loom.Core;

namespace Loom.Cli.Tests;

public class CommandLineParserTests
{
    [Fact]
    public void ParseRun_ReadsEveryOption()
    {
        var options = CommandLineParser.ParseRun(
        [
            "demo.loom.json", "--environment", "staging", "--set", "a=b=c", "--task", "exec", "--working-directory", "sub",
            "--verbose", "--dry-run", "--no-ado", "--plugins", "p1", "--plugins", "p2",
        ]);

        Assert.Equal("demo.loom.json", options.ProjectFile);
        Assert.Equal("staging", options.VariableOverrides["environment"]);
        Assert.Equal("b=c", options.VariableOverrides["a"]);
        Assert.Equal("exec", options.OnlyTask);
        Assert.Equal(Path.GetFullPath("sub"), options.WorkingDirectory);
        Assert.True(options.Verbose);
        Assert.True(options.DryRun);
        Assert.False(options.AzureDevOps);
        Assert.Equal(["p1", "p2"], options.PluginDirectories);
    }

    [Fact]
    public void ParseRun_HasSensibleDefaults()
    {
        var options = CommandLineParser.ParseRun(["demo.loom.json"]);

        Assert.Null(options.WorkingDirectory);
        Assert.Null(options.OnlyTask);
        Assert.Null(options.AzureDevOps);
        Assert.False(options.DryRun);
        Assert.Empty(options.VariableOverrides);
    }

    [Theory]
    [InlineData()]
    [InlineData("a.json", "b.json")]
    [InlineData("a.json", "--set")]
    [InlineData("a.json", "--set", "novalue")]
    [InlineData("a.json", "--set", "=value")]
    public void ParseRun_ThrowsForBadArguments(params string[] args) =>
        Assert.Throws<LoomException>(() => CommandLineParser.ParseRun(args));
}
