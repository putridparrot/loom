using System.Text.Json;
using Json.Schema;
using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Cli.Tests;

public class SchemaTests
{
    public static TheoryData<string> BuiltInTaskNames() => new(BuiltInTasks.All().Select(task => task.Name).Order());

    // A task reports every input it accepts when it's given one it doesn't, so this catches an
    // option added to the task's TaskOptions without a matching property, or a misnamed one.
    [Theory]
    [MemberData(nameof(BuiltInTaskNames))]
    public async Task EveryBuiltInTask_DescribesTheInputsItAccepts(string taskName)
    {
        var task = BuiltInTasks.All().Single(t => t.Name == taskName);

        var error = await Assert.ThrowsAsync<LoomTaskException>(() =>
            task.ExecuteAsync(NewContext(new() { ["not-an-input"] = "x" }), CancellationToken.None));

        const string marker = "Valid inputs: ";
        var accepted = error.Message[(error.Message.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..].TrimEnd('.').Split(", ");

        Assert.Equal(accepted.Order(), TaskInputs.Describe(task).Select(input => input.Name).Order());
    }

    [Theory]
    [MemberData(nameof(BuiltInTaskNames))]
    public async Task ABuiltInTaskWithRequiredInputs_FailsForOneOfThemWhenNoneAreGiven(string taskName)
    {
        var task = BuiltInTasks.All().Single(t => t.Name == taskName);
        var required = TaskInputs.Describe(task).Where(input => input.Required).Select(input => input.Name).ToList();
        if (required.Count == 0)
        {
            return;   // running it would do something
        }

        var error = await Assert.ThrowsAsync<LoomTaskException>(() => task.ExecuteAsync(NewContext([]), CancellationToken.None));

        Assert.Contains(required, name => error.Message.Contains($"missing required input '{name}'", StringComparison.Ordinal));
    }

    [Fact]
    public void TheSchemaOnTheWebsite_IsUpToDate()
    {
        var path = Path.Combine(RepositoryRoot(), "site", "schema", "loom.schema.json");
        var committed = File.ReadAllText(path).ReplaceLineEndings("\n");

        Assert.True(
            committed == LoomSchema.GenerateText(BuiltInTasks.All()),
            "site/schema/loom.schema.json is out of date. Regenerate it: dotnet run --project src/Loom.Cli -- schema --output site/schema/loom.schema.json");
    }

    [Fact]
    public void AProjectUsingEveryKindOfInput_IsValid()
    {
        var errors = Validate("""
            {
              "$schema": "https://example.com/loom.schema.json",
              "name": "demo",
              "variables": { "configuration": "Release" },
              "secrets": ["token"],
              "parameters": { "token": { "fromEnvironment": "TOKEN", "secret": true } },
              "defaultTarget": "build",
              "maxParallel": 2,
              "targets": {
                "build": {
                  "description": "Build it",
                  "incremental": { "inputs": ["src/**"], "outputs": ["bin/**"] },
                  "when": { "configuration": { "notEquals": "Skip" } },
                  "steps": [
                    { "task": "dotnet-build", "inputs": { "project": "a.csproj", "noRestore": "$(no_restore)" }, "retries": 1 },
                    { "task": "dotnet-test", "inputs": { "project": ["a.csproj", "b.csproj"], "noBuild": true } },
                    { "task": "exec", "inputs": { "command": "tool", "arguments": "a b", "successExitCodes": [0, 1] } },
                    { "task": "git-clone", "inputs": { "repository": "https://example.com/r.git", "depth": 1 } },
                    { "task": "my-plugin-task", "inputs": { "anything": "goes" } }
                  ],
                  "finally": [{ "task": "docker-compose-down", "inputs": { "file": "compose.yml" } }]
                }
              }
            }
            """);

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("""{ "steps": [{ "task": "dotnet-build", "inputs": { "projct": "a.csproj" } }] }""", "an unknown input")]
    [InlineData("""{ "steps": [{ "task": "dotnet-build" }] }""", "no inputs, when one is required")]
    [InlineData("""{ "steps": [{ "task": "copy-files", "inputs": { "files": "*.txt" } }] }""", "a missing required input")]
    [InlineData("""{ "steps": [{ "task": "exec", "inputs": { "command": ["a", "b"] } }] }""", "a list for a single value")]
    [InlineData("""{ "steps": [{ "task": "exec", "inputs": { "command": "a" }, "retrys": 2 }] }""", "an unknown step property")]
    [InlineData("""{ "targets": { "a": { "step": [] } } }""", "an unknown target property")]
    [InlineData("""{ "stepz": [] }""", "no steps or targets")]
    [InlineData("""{ "steps": [], "when": {} }""", "an unknown project property")]
    [InlineData("""{ "targets": { "a": { "when": { "v": { "equals": "x", "notEquals": "y" } } } } }""", "a condition with both comparisons")]
    public void AProjectWithAMistake_IsInvalid(string project, string mistake) =>
        Assert.True(Validate(project).Count > 0, $"Expected {mistake} to be reported.");

    [Fact]
    public void ATaskWithoutOptionProperties_AcceptsAnyInputs()
    {
        var schema = LoomSchema.Generate([new StringInputsTask()]);

        Assert.DoesNotContain("inputs-string-inputs", schema["definitions"]!.AsObject().Select(entry => entry.Key));
    }

    [Fact]
    public void Describe_UsesTheAttributeAndCamelCase()
    {
        var inputs = TaskInputs.Describe(new DescribedTask());

        Assert.Equal(
            [
                new TaskInputDescriptor("sourceFile", TaskInputKind.Text, Required: true),
                new TaskInputDescriptor("tag", TaskInputKind.List, Required: false),
                new TaskInputDescriptor("force", TaskInputKind.Flag, Required: false),
                new TaskInputDescriptor("count", TaskInputKind.Number, Required: false),
                new TaskInputDescriptor("codes", TaskInputKind.NumberList, Required: false),
            ],
            inputs);
    }

    [Fact]
    public void ParseSchema_ReadsItsOptions()
    {
        var options = CommandLineParser.ParseSchema(["--output", "s.json", "--plugins", "p1", "--plugins", "p2"]);

        Assert.Equal("s.json", options.OutputFile);
        Assert.Equal(["p1", "p2"], options.PluginDirectories);
    }

    [Theory]
    [InlineData("--output")]
    [InlineData("--unknown")]
    public void ParseSchema_RejectsABadOption(string argument) =>
        Assert.Throws<LoomException>(() => CommandLineParser.ParseSchema([argument]));

    private static IReadOnlyList<string> Validate(string project)
    {
        var schema = JsonSchema.FromText(LoomSchema.GenerateText(BuiltInTasks.All()));
        using var document = JsonDocument.Parse(project);

        var result = schema.Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List });
        return result.IsValid
            ? []
            : (result.Details ?? []).Where(detail => detail.Errors is not null).SelectMany(detail => detail.Errors!.Values).ToList();
    }

    private static StepContext NewContext(Dictionary<string, string> inputs) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = Path.GetTempPath(), Logger = NullLogger.Instance },
        DisplayName = "step",
        Inputs = inputs,
    };

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Loom.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Loom.slnx not found above the test output directory.");
    }

    private sealed class StringInputsTask : ITask
    {
        public string Name => "string-inputs";

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class DescribedTask : ITask
    {
        public string Name => "described";

        [TaskInput(Required = true)]
        public InputString SourceFile { get; init; }

        [TaskInput(Name = "tag")]
        public IReadOnlyList<InputString>? Tags { get; init; }

        public bool? Force { get; init; }

        public int? Count { get; init; }

        public IReadOnlyList<int>? Codes { get; init; }

        public string? NotAnOption { get; init; }

        public InputString ReadOnly => default;

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
