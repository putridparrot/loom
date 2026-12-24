using Loom.Core;

namespace Loom.Cli.Tests;

public sealed class CSharpWorkflowTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("loom-cs-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Arguments_KeepEveryOptionForTheWorkflow()
    {
        Assert.Equal(
            ["run", "--file", "a.loom.cs", "--", "--environment", "staging", "--help"],
            CSharpWorkflow.Arguments("a.loom.cs", ["--environment", "staging", "--help"]));
        Assert.Equal(["run", "--file", "a.loom.cs", "--"], CSharpWorkflow.Arguments("a.loom.cs", []));
        Assert.Equal(["run", "--file", "a.loom.cs", "--", "--list"], CSharpWorkflow.Arguments("a.loom.cs", ["--", "--list"]));
    }

    [Theory]
    [InlineData("workflow.loom.cs", true)]
    [InlineData("build/Build.LOOM.JSON", true)]
    [InlineData("tasks", false)]
    [InlineData("--file.cs", false)]
    public void IsWorkflowFile_GoesByTheExtension(string argument, bool expected) =>
        Assert.Equal(expected, CSharpWorkflow.IsWorkflowFile(argument));

    [Fact]
    public async Task RunAsync_PassesTheOptionsAndReturnsTheExitCode()
    {
        var file = Path.Combine(_directory, "w.loom.cs");
        var output = Path.Combine(_directory, "args.txt");
        File.WriteAllText(file, "File.WriteAllLines(args[0], args[1..]);\nreturn 7;\n");

        Assert.Equal(7, await CSharpWorkflow.RunAsync(file, [output, "--environment", "staging", "a b", "--help"]));

        Assert.Equal(["--environment", "staging", "a b", "--help"], File.ReadAllLines(output));
    }

    [Fact]
    public async Task RunAsync_AMissingFile_IsAClearError() =>
        Assert.Contains("Workflow file not found", (await Assert.ThrowsAsync<LoomException>(() => CSharpWorkflow.RunAsync("nope.loom.cs", []))).Message);
}
