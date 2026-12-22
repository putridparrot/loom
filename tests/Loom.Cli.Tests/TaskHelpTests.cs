using Loom.Core;

namespace Loom.Cli.Tests;

public class TaskHelpTests
{
    [Fact]
    public void List_ShowsEachTaskWithItsDescription_AndMarksPluginTasks()
    {
        var text = TaskHelp.List([new ZebraTask(), new DescribedTask()], new HashSet<string> { "described" });

        Assert.Equal(
            Lines(
                "Available tasks:",
                "  described       Copies a file.",
                "  zebra (plugin)",
                "",
                "Run 'loom tasks <task>' to see a task's inputs."),
            text);
    }

    [Fact]
    public void Describe_ShowsTheDescription_ThenEachInput()
    {
        var text = TaskHelp.Describe(new DescribedTask());

        Assert.Equal(
            Lines(
                "described",
                "",
                "  Copies a file.",
                "",
                "Inputs:",
                "  source  text, required  The file to copy.",
                "  force   true/false",
                "  codes   number list     Exit codes that count."),
            text);
    }

    [Fact]
    public void Describe_SaysWhenATaskDoesNotDescribeItsInputs()
    {
        var text = TaskHelp.Describe(new ZebraTask());

        Assert.Equal(Lines("zebra", "", "This task doesn't describe its inputs; see its documentation."), text);
    }

    [Fact]
    public void ParseTasks_ReadsATaskNameAndPluginDirectories()
    {
        var options = CommandLineParser.ParseTasks(["--plugins", "p1", "dotnet-build", "--plugins", "p2"]);

        Assert.Equal("dotnet-build", options.TaskName);
        Assert.Equal(["p1", "p2"], options.PluginDirectories);
    }

    [Fact]
    public void ParseTasks_WithNoArguments_ListsEveryTask()
    {
        var options = CommandLineParser.ParseTasks([]);

        Assert.Null(options.TaskName);
        Assert.Empty(options.PluginDirectories);
    }

    [Theory]
    [InlineData("a", "b")]
    [InlineData("--plugins")]
    [InlineData("--unknown")]
    public void ParseTasks_RejectsBadArguments(params string[] arguments) =>
        Assert.Throws<LoomException>(() => CommandLineParser.ParseTasks(arguments));

    private static string Lines(params string[] lines) => string.Join(Environment.NewLine, lines) + Environment.NewLine;

    [TaskDescription("Copies a file.")]
    private sealed class DescribedTask : ITask
    {
        public string Name => "described";

        [TaskInput(Required = true, Description = "The file to copy.")]
        public InputString Source { get; init; }

        public bool? Force { get; init; }

        [TaskInput(Description = "Exit codes that count.")]
        public IReadOnlyList<int>? Codes { get; init; }

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ZebraTask : ITask
    {
        public string Name => "zebra";

        public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
