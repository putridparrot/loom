using Microsoft.Extensions.Logging;

namespace Loom.Core.Tests;

public sealed class WorkflowLogFileTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("loom-log-file-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void Parse_ReadsTheLogFileAsAFullPath()
    {
        var options = RunArguments.Parse(["--log-file", "logs/run.log"]);

        Assert.Equal(Path.GetFullPath("logs/run.log"), options.LogFile);
        Assert.Throws<LoomException>(() => RunArguments.Parse(["--log-file"]));
    }

    [Fact]
    public async Task TheLogFile_HasDebugEntries_ThatTheConsoleLeavesOut()
    {
        var path = Path.Combine(_directory, "run.log");
        var workflow = new Workflow("test").Step("Talk", ctx =>
        {
            ctx.Workflow.Logger.LogDebug("detail for the file");
            ctx.Workflow.Logger.LogInformation("news for everyone");
        });

        var console = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(["--log-file", path, "--ci", "none"])));
        var file = File.ReadAllText(path);

        Assert.DoesNotContain("detail for the file", console);
        Assert.Contains("news for everyone", console);
        Assert.Contains("dbug: detail for the file", file);
        Assert.Contains("info: news for everyone", file);
        Assert.Contains("Workflow completed successfully.", file);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} ", file);
    }

    [Fact]
    public async Task TheLogFile_RedactsSecrets()
    {
        var path = Path.Combine(_directory, "run.log");
        var workflow = new Workflow("test")
            .WithSecret("token", "hunter2-value")
            .Step("Leak", ctx => ctx.Workflow.Logger.LogDebug("the token is hunter2-value"));

        await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--log-file", path]));

        var file = File.ReadAllText(path);
        Assert.Contains("the token is ***", file);
        Assert.DoesNotContain("hunter2-value", file);
    }

    [Fact]
    public async Task TheLogFile_ReplacesAnEarlierOne_AndItsFolderIsCreated()
    {
        var path = Path.Combine(_directory, "logs", "nested", "run.log");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "from an earlier run");

        await ConsoleCapture.CaptureAsync(async () => await new Workflow("test").Step("One", _ => { }).RunAsync(["--log-file", path]));

        Assert.DoesNotContain("from an earlier run", File.ReadAllText(path));

        var fresh = Path.Combine(_directory, "new-folder", "run.log");
        await ConsoleCapture.CaptureAsync(async () => await new Workflow("test").Step("One", _ => { }).RunAsync(["--log-file", fresh]));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public async Task TheLogFile_SaysWhatEachProcessRan_AndHowItEnded()
    {
        var path = Path.Combine(_directory, "run.log");
        var workflow = new Workflow("test")
            .WithSecret("token", "t0ken-value")
            .Step("Version", (ctx, ct) => ProcessRunner.RunCheckedAsync(
                ctx,
                "dotnet --version",
                "dotnet",
                ["--version"],
                new ProcessRunOptions { EnvironmentVariables = new Dictionary<string, string> { ["LOOM_TOKEN"] = "t0ken-value" } },
                ct));

        await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(["--log-file", path])));

        var file = File.ReadAllText(path);
        Assert.Contains("dbug: Running: dotnet --version (in ", file);
        Assert.Contains("dbug: With environment variables: LOOM_TOKEN", file);
        Assert.Matches(@"dbug: dotnet exited with code 0 after \d+[.,]\ds\.", file);
        Assert.DoesNotContain("t0ken-value", file);
    }

    [Theory]
    [InlineData(new[] { "build", "a.csproj" }, "dotnet build a.csproj")]
    [InlineData(new[] { "commit", "-m", "two words" }, "dotnet commit -m \"two words\"")]
    [InlineData(new[] { "", "say \"hi\"" }, "dotnet \"\" \"say \\\"hi\\\"\"")]
    public void DescribeCommand_QuotesWhatNeedsIt(string[] arguments, string expected) =>
        Assert.Equal(expected, ProcessRunner.DescribeCommand("dotnet", arguments));

    [Fact]
    public async Task ADryRun_WritesNoLogFile()
    {
        var path = Path.Combine(_directory, "run.log");

        await ConsoleCapture.CaptureAsync(async () => await new Workflow("test").Step("One", _ => { }).RunAsync(["--dry-run", "--log-file", path]));

        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task ALogFileThatCannotBeCreated_FailsTheRunBeforeAnyStep()
    {
        var ran = false;
        var workflow = new Workflow("test").Step("One", _ => ran = true);

        // The path is an existing directory, so it can't be opened as a file.
        var exitCode = 0;
        await ConsoleCapture.CaptureAsync(async () => exitCode = await workflow.RunAsync(["--log-file", _directory]));

        Assert.Equal(1, exitCode);
        Assert.False(ran);
    }
}
