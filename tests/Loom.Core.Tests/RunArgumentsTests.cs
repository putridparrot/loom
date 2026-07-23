namespace Loom.Core.Tests;

public class RunArgumentsTests
{
    [Fact]
    public void Parse_MapsEnvironmentToVariableOverride()
    {
        var options = RunArguments.Parse(["--environment", "staging"]);

        Assert.Equal("staging", options.VariableOverrides["environment"]);
    }

    [Fact]
    public void Parse_SetAddsArbitraryVariable()
    {
        var options = RunArguments.Parse(["--set", "region=eu-west-1"]);

        Assert.Equal("eu-west-1", options.VariableOverrides["region"]);
    }

    [Fact]
    public void Parse_ThrowsWhenSetIsMissingEquals()
    {
        Assert.Throws<LoomException>(() => RunArguments.Parse(["--set", "no-equals-here"]));
    }

    [Fact]
    public void Parse_ThrowsForUnknownOption()
    {
        Assert.Throws<LoomException>(() => RunArguments.Parse(["--not-a-real-option"]));
    }

    [Fact]
    public void Parse_ThrowsWhenOptionIsMissingItsValue()
    {
        Assert.Throws<LoomException>(() => RunArguments.Parse(["--environment"]));
    }

    [Fact]
    public void Parse_ReadsStepAndVerboseFlags()
    {
        var options = RunArguments.Parse(["--step", "build", "--verbose"]);

        Assert.Equal("build", options.OnlyStep);
        Assert.True(options.Verbose);
    }
}
