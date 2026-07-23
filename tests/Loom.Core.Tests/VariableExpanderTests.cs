using Loom.Core;

namespace Loom.Core.Tests;

public class VariableExpanderTests
{
    [Fact]
    public void Expand_ReplacesKnownToken()
    {
        var variables = new Dictionary<string, string> { ["environment"] = "staging" };

        var result = VariableExpander.Expand("appsettings.$(environment).json", variables);

        Assert.Equal("appsettings.staging.json", result);
    }

    [Fact]
    public void Expand_ReplacesMultipleTokens()
    {
        var variables = new Dictionary<string, string>
        {
            ["owner"] = "team-a",
            ["environment"] = "prod",
        };

        var result = VariableExpander.Expand("$(owner)/$(environment)", variables);

        Assert.Equal("team-a/prod", result);
    }

    [Fact]
    public void Expand_ThrowsForUndefinedVariable()
    {
        var variables = new Dictionary<string, string>();

        var ex = Assert.Throws<LoomException>(() => VariableExpander.Expand("$(missing)", variables));

        Assert.Contains("missing", ex.Message);
    }

    [Fact]
    public void ExpandAll_ExpandsEveryValue()
    {
        var variables = new Dictionary<string, string> { ["environment"] = "dev" };
        var inputs = new Dictionary<string, string>
        {
            ["source"] = "appsettings.json",
            ["overlay"] = "appsettings.$(environment).json",
        };

        var result = VariableExpander.ExpandAll(inputs, variables);

        Assert.Equal("appsettings.json", result["source"]);
        Assert.Equal("appsettings.dev.json", result["overlay"]);
    }
}
