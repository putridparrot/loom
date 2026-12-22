using Loom.Core;
using Loom.Testing;
using LoomSamplePlugin;

namespace LoomSamplePlugin.Tests;

/// <summary>Tests for the sample plugin's task, using TaskHarness from LoomRunner.Testing.</summary>
public class GreetingTaskTests
{
    [Fact]
    public async Task GreetsTheNamedPersonAndStoresTheGreeting()
    {
        var harness = new TaskHarness().WithInput("name", "Ada");

        await harness.RunAsync(new GreetingTask());

        Assert.Equal("Hello, Ada! (from a Loom plugin)", harness.Variables["greeting"]);
        Assert.Contains("Hello, Ada! (from a Loom plugin)", harness.Logger.Messages);
    }

    [Fact]
    public async Task GreetsTheWorldByDefault()
    {
        var harness = new TaskHarness();

        await harness.RunAsync(new GreetingTask());

        Assert.Equal("Hello, world! (from a Loom plugin)", harness.Variables["greeting"]);
    }

    [Fact]
    public async Task TheNameCanComeFromAVariable()
    {
        var harness = new TaskHarness().WithVariable("who", "Grace").WithInput("name", "$(who)");

        await harness.RunAsync(new GreetingTask());

        Assert.Equal("Hello, Grace! (from a Loom plugin)", harness.Variables["greeting"]);
    }

    [Fact]
    public async Task AMisspelledInputIsAnError()
    {
        var harness = new TaskHarness("Greet").WithInput("nmae", "Ada");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(new GreetingTask()));

        Assert.Contains("nmae", ex.Message);
    }

    [Fact]
    public void TellsTheDryRunWhichVariableItSets() =>
        Assert.Equal(["greeting"], new GreetingTask().VariablesSet(new Dictionary<string, string>()));
}
