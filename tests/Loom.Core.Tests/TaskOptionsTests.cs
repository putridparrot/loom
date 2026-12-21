using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Core.Tests;

public class TaskOptionsTests
{
    [Fact]
    public void GetList_FromTheProperty_ExpandsEachItem()
    {
        var context = NewContext();
        context.Workflow.Variables["v"] = "a, b";

        Assert.Equal(["x", "a, b"], Options(context).GetList("items", ["x", "$(v)"]));
    }

    [Fact]
    public void GetList_FromAListInput() =>
        Assert.Equal(["x", "y"], Options(NewContext(lists: new() { ["items"] = ["x", "y"] })).GetList("items", null));

    [Fact]
    public void GetList_AStringInputIsOneItemNotSplitOnCommas() =>
        Assert.Equal(["x, y"], Options(NewContext(inputs: new() { ["items"] = "x, y" })).GetList("items", null));

    [Fact]
    public void GetList_SplitsTheRawStringBeforeExpandingIt()
    {
        var context = NewContext(inputs: new() { ["items"] = "a b" }, raw: new() { ["items"] = "a $(v)" });
        context.Workflow.Variables["v"] = "c d";

        Assert.Equal(["a", "c d"], Options(context).GetList("items", null, CommandLineTokenizer.Split));
    }

    [Fact]
    public void GetList_IsEmptyWhenNotSet() => Assert.Empty(Options(NewContext()).GetList("items", null));

    [Fact]
    public void GetRequiredList_ThrowsWhenEmpty() =>
        Assert.Contains("missing required input 'items'", Assert.Throws<LoomTaskException>(() => Options(NewContext()).GetRequiredList("items", [])).Message);

    [Fact]
    public void SettingAListBothWays_Throws() =>
        Assert.Contains("both", Assert.Throws<LoomTaskException>(() =>
            Options(NewContext(lists: new() { ["items"] = ["x"] })).GetList("items", ["y"])).Message);

    [Fact]
    public void AListGivenForASingleValue_Throws() =>
        Assert.Contains("not a list", Assert.Throws<LoomTaskException>(() =>
            Options(NewContext(lists: new() { ["name"] = ["x"] })).Get("name", default, "fallback")).Message);

    [Fact]
    public void AnUnknownListInput_Throws() =>
        Assert.Contains("itemz", Assert.Throws<LoomTaskException>(() => Options(NewContext(lists: new() { ["itemz"] = ["x"] }))).Message);

    [Theory]
    [InlineData("3", 3)]
    [InlineData("", null)]
    public void GetInt_ParsesAnInput(string value, int? expected) =>
        Assert.Equal(expected, Options(NewContext(inputs: new() { ["count"] = value })).GetInt("count", null));

    [Fact]
    public void GetInt_PrefersTheProperty() => Assert.Equal(4, Options(NewContext()).GetInt("count", 4));

    [Fact]
    public void GetInt_ThrowsForANonNumber() =>
        Assert.Contains("whole number", Assert.Throws<LoomTaskException>(() =>
            Options(NewContext(inputs: new() { ["count"] = "three" })).GetInt("count", null)).Message);

    [Fact]
    public void GetOptional_IsNullWhenNotSet() => Assert.Null(Options(NewContext()).GetOptional("name", default));

    [Fact]
    public void GetEnvironment_SplitsAtTheFirstEquals()
    {
        var environment = Options(NewContext(lists: new() { ["items"] = ["A=1", "B=x=y", "C="] })).GetEnvironment("items", null);

        Assert.Equal(new Dictionary<string, string> { ["A"] = "1", ["B"] = "x=y", ["C"] = "" }, environment);
    }

    [Fact]
    public void GetEnvironment_IsNullWhenNotSet() => Assert.Null(Options(NewContext()).GetEnvironment("items", null));

    [Theory]
    [InlineData("NOEQUALS")]
    [InlineData("=value")]
    public void GetEnvironment_RejectsAnItemWithoutAKey(string item) =>
        Assert.Contains("KEY=VALUE", Assert.Throws<LoomTaskException>(() => Options(NewContext(lists: new() { ["items"] = [item] })).GetEnvironment("items", null)).Message);

    [Theory]
    [InlineData("", null)]
    [InlineData("true", true)]
    [InlineData("False", false)]
    public void GetOptionalBool_HasThreeStates(string value, bool? expected) =>
        Assert.Equal(expected, Options(NewContext(inputs: new() { ["name"] = value })).GetOptionalBool("name", null));

    private static TaskOptions Options(StepContext context) => new(context, "items", "name", "count");

    private static StepContext NewContext(
        Dictionary<string, string>? inputs = null,
        Dictionary<string, IReadOnlyList<string>>? lists = null,
        Dictionary<string, string>? raw = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = ".", Logger = NullLogger.Instance },
        DisplayName = "step",
        Inputs = inputs ?? [],
        ListInputs = lists ?? [],
        RawInputs = raw ?? [],
    };
}
