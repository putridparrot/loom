using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Core.Tests;

public class StepContextTests
{
    [Theory]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData("FALSE", false)]
    [InlineData("", false)]
    public void GetBool_ParsesIgnoringCase(string value, bool expected) =>
        Assert.Equal(expected, NewContext(value).GetBool("flag"));

    [Fact]
    public void GetBool_UsesTheDefaultWhenMissing() => Assert.True(NewContext("x").GetBool("other", defaultValue: true));

    [Fact]
    public void GetBool_RejectsAnythingElse() =>
        Assert.Contains("'flag'", Assert.Throws<LoomTaskException>(() => NewContext("yes").GetBool("flag")).Message);

    private static StepContext NewContext(string value) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = ".", Logger = NullLogger.Instance },
        DisplayName = "step",
        Inputs = new Dictionary<string, string> { ["flag"] = value },
    };
}
