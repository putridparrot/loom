using System.Text.Json.Nodes;
using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public sealed class TransformConfigTaskTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("loom-transform-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task ExecuteAsync_MergesNestedObjectsAndReplacesEverythingElse()
    {
        Write("base.json", """{ /* comment */ "a": { "keep": 1, "change": 1 }, "list": [1, 2], "same": "x", }""");
        Write("overlay.json", """{ "a": { "change": 2, "add": 3 }, "list": [9], "gone": null }""");

        await RunAsync("out/result.json");

        var expected = JsonNode.Parse("""{ "a": { "keep": 1, "change": 2, "add": 3 }, "list": [9], "same": "x", "gone": null }""");
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(Read("out/result.json"))));
    }

    [Fact]
    public async Task ExecuteAsync_LeavesTheSourceAloneWhenGivenADifferentOutput()
    {
        Write("base.json", """{ "a": 1 }""");
        Write("overlay.json", """{ "a": 2 }""");

        await RunAsync("result.json");

        Assert.Equal("""{ "a": 1 }""", Read("base.json"));
    }

    [Fact]
    public async Task ExecuteAsync_RequiresAnOutputAndLeavesTheSourceAlone()
    {
        Write("base.json", """{ "a": 1 }""");
        Write("overlay.json", """{ "a": 2 }""");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync(output: null));

        Assert.Contains("output", ex.Message);
        Assert.Equal("""{ "a": 1 }""", Read("base.json"));
    }

    [Fact]
    public async Task ExecuteAsync_MatchesKeysIgnoringCaseAndKeepsTheBaseSpelling()
    {
        Write("base.json", """{ "Logging": { "Level": "Info", "Keep": 1 } }""");
        Write("overlay.json", """{ "logging": { "LEVEL": "Debug", "New": 2 } }""");

        await RunAsync("result.json");

        var expected = JsonNode.Parse("""{ "Logging": { "Level": "Debug", "Keep": 1, "New": 2 } }""");
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(Read("result.json"))));
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenAnOverlayKeyMatchesSeveralBaseKeys()
    {
        Write("base.json", """{ "a": 1, "A": 2 }""");
        Write("overlay.json", """{ "a": 3 }""");

        await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync("result.json"));
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenAFileIsMissing()
    {
        await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync("result.json"));
        Write("base.json", "{}");
        await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync("result.json"));
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsWhenTheRootIsNotAnObject()
    {
        Write("base.json", "[]");
        Write("overlay.json", "{}");

        await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync("result.json"));
    }

    private void Write(string name, string content) => File.WriteAllText(Path.Combine(_directory, name), content);

    private string Read(string name) => File.ReadAllText(Path.Combine(_directory, name));

    // async so a synchronous throw from the task surfaces through the returned Task.
    private async Task RunAsync(string? output)
    {
        var inputs = new Dictionary<string, string> { ["source"] = "base.json", ["overlay"] = "overlay.json" };
        if (output is not null)
        {
            inputs["output"] = output;
        }

        await new TransformConfigTask().ExecuteAsync(
            new StepContext
            {
                Workflow = new WorkflowContext { WorkingDirectory = _directory, Logger = NullLogger.Instance },
                DisplayName = "transform",
                Inputs = inputs,
            },
            CancellationToken.None);
    }
}
