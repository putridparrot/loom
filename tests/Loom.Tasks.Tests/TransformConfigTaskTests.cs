using System.Text.Json.Nodes;
using Loom.Core;
using Loom.Testing;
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

    [Fact]
    public async Task ExecuteAsync_TakesItsOptionsAsProperties()
    {
        Write("base.json", """{ "a": 1 }""");
        Write("overlay.json", """{ "a": 2 }""");

        await new TransformConfigTask { Source = "base.json", Overlays = ["overlay.json"], Output = "result.json" }.ExecuteAsync(
            NewContext(new Dictionary<string, string>()),
            CancellationToken.None);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "a": 2 }"""), JsonNode.Parse(Read("result.json"))));
    }

    [Fact]
    public async Task ExecuteAsync_ThrowsForAnUnknownInput()
    {
        var context = NewContext(new Dictionary<string, string> { ["source"] = "base.json", ["overlay"] = "overlay.json", ["output"] = "out.json", ["ouput"] = "x" });

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => new TransformConfigTask().ExecuteAsync(context, CancellationToken.None));

        Assert.Contains("ouput", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_MergesSeveralOverlaysInOrder_ALaterOneWinning()
    {
        Write("base.json", """{ "a": 1, "b": 1, "c": { "x": 1, "y": 1 } }""");
        Write("staging.json", """{ "b": 2, "c": { "x": 2 } }""");
        Write("local.json", """{ "c": { "x": 3 }, "d": 3 }""");

        await RunWithAsync(new TransformConfigTask { Source = "base.json", Overlays = ["staging.json", "local.json"], Output = "result.json" });

        var expected = JsonNode.Parse("""{ "a": 1, "b": 2, "c": { "x": 3, "y": 1 }, "d": 3 }""");
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(Read("result.json"))));
    }

    [Fact]
    public async Task ExecuteAsync_TakesSeveralOverlaysAsAListInput()
    {
        Write("base.json", """{ "a": 1 }""");
        Write("one.json", """{ "a": 2 }""");
        Write("two.json", """{ "a": 3 }""");
        var context = new StepContext
        {
            Workflow = new WorkflowContext { WorkingDirectory = _directory, Logger = NullLogger.Instance },
            DisplayName = "transform",
            Inputs = new Dictionary<string, string> { ["source"] = "base.json", ["output"] = "result.json" },
            ListInputs = new Dictionary<string, IReadOnlyList<string>> { ["overlay"] = ["one.json", "two.json"] },
        };

        await new TransformConfigTask().ExecuteAsync(context, CancellationToken.None);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "a": 3 }"""), JsonNode.Parse(Read("result.json"))));
    }

    [Fact]
    public async Task ExecuteAsync_FailsForAMissingOverlay_UnlessOverlaysAreOptional()
    {
        Write("base.json", """{ "a": 1 }""");
        Write("staging.json", """{ "a": 2 }""");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            RunWithAsync(new TransformConfigTask { Source = "base.json", Overlays = ["staging.json", "local.json"], Output = "result.json" }));
        Assert.Contains("local.json", ex.Message);

        var logger = new RecordingLogger();
        await RunWithAsync(
            new TransformConfigTask { Source = "base.json", Overlays = ["staging.json", "local.json"], Output = "result.json", OptionalOverlays = true },
            logger);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "a": 2 }"""), JsonNode.Parse(Read("result.json"))));
        Assert.Contains(logger.Messages, m => m.Contains("Skipped") && m.Contains("local.json"));
    }

    [Fact]
    public async Task ExecuteAsync_WithNoOptionalOverlayThere_CopiesTheSource()
    {
        Write("base.json", """{ "a": 1 }""");

        await RunWithAsync(new TransformConfigTask { Source = "base.json", Overlays = ["local.json"], Output = "result.json", OptionalOverlays = true });

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "a": 1 }"""), JsonNode.Parse(Read("result.json"))));
    }

    [Fact]
    public async Task ExecuteAsync_LeavesColonKeysAlone_ByDefault()
    {
        Write("base.json", """{ "Logging": { "Level": "Info" } }""");
        Write("overlay.json", """{ "Logging:Level": "Debug", "https://example.com": true }""");

        await RunAsync("result.json");

        var expected = JsonNode.Parse("""{ "Logging": { "Level": "Info" }, "Logging:Level": "Debug", "https://example.com": true }""");
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(Read("result.json"))));
    }

    [Fact]
    public async Task ExecuteAsync_WithKeyPaths_SetsNestedValues_IgnoringCase_AndMakesMissingObjects()
    {
        Write("base.json", """{ "Logging": { "LogLevel": { "Default": "Information", "Microsoft": "Warning" } } }""");
        Write("overlay.json", """{ "logging:loglevel:default": "Debug", "Features:Beta:Enabled": true, "Outer": { "Inner:Value": 1 } }""");

        await RunWithAsync(new TransformConfigTask { Source = "base.json", Overlays = ["overlay.json"], Output = "result.json", KeyPaths = true });

        var expected = JsonNode.Parse("""
            {
              "Logging": { "LogLevel": { "Default": "Debug", "Microsoft": "Warning" } },
              "Features": { "Beta": { "Enabled": true } },
              "Outer": { "Inner": { "Value": 1 } }
            }
            """);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(Read("result.json"))));
    }

    [Fact]
    public async Task ExecuteAsync_WithKeyPaths_MergesAnObjectAtThePathsEnd()
    {
        Write("base.json", """{ "A": { "B": { "keep": 1, "change": 1 } } }""");
        Write("overlay.json", """{ "A:B": { "change": 2 } }""");

        await RunWithAsync(new TransformConfigTask { Source = "base.json", Overlays = ["overlay.json"], Output = "result.json", KeyPaths = true });

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "A": { "B": { "keep": 1, "change": 2 } } }"""), JsonNode.Parse(Read("result.json"))));
    }

    [Theory]
    [InlineData("""{ "A": "text" }""", """{ "A:B": 1 }""", "'A' is a value, not an object")]
    [InlineData("""{ "A": [1, 2] }""", """{ "A:0": 1 }""", "'A' is an array")]
    [InlineData("""{ "A": {} }""", """{ "A::B": 1 }""", "empty part")]
    [InlineData("""{ "A": {} }""", """{ ":A": 1 }""", "empty part")]
    public async Task ExecuteAsync_WithKeyPaths_RejectsAPathItCantFollow(string source, string overlay, string expected)
    {
        Write("base.json", source);
        Write("overlay.json", overlay);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            RunWithAsync(new TransformConfigTask { Source = "base.json", Overlays = ["overlay.json"], Output = "result.json", KeyPaths = true }));

        Assert.Contains(expected, ex.Message);
        Assert.Contains("overlay.json", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_TakesKeyPathsAndOptionalOverlaysAsInputs()
    {
        Write("base.json", """{ "A": { "B": 1 } }""");
        Write("overlay.json", """{ "A:B": 2 }""");
        var context = NewContext(new Dictionary<string, string>
        {
            ["source"] = "base.json", ["overlay"] = "overlay.json", ["output"] = "result.json", ["keyPaths"] = "true", ["optionalOverlays"] = "true",
        });

        await new TransformConfigTask().ExecuteAsync(context, CancellationToken.None);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "A": { "B": 2 } }"""), JsonNode.Parse(Read("result.json"))));
    }

    private async Task RunWithAsync(TransformConfigTask task, RecordingLogger? logger = null)
    {
        var context = new StepContext
        {
            Workflow = new WorkflowContext { WorkingDirectory = _directory, Logger = (Microsoft.Extensions.Logging.ILogger?)logger ?? NullLogger.Instance },
            DisplayName = "transform",
            Inputs = new Dictionary<string, string>(),
        };

        await task.ExecuteAsync(context, CancellationToken.None);
    }

    private StepContext NewContext(Dictionary<string, string> inputs) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = _directory, Logger = NullLogger.Instance },
        DisplayName = "transform",
        Inputs = inputs,
    };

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
