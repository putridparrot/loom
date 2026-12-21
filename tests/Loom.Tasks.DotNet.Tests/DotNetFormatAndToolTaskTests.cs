using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.DotNet.Tests;

public class DotNetFormatAndToolTaskTests
{
    [Fact]
    public void Test_AddsResultsCoverageAndTheOtherNewOptions()
    {
        var task = new DotNetTestTask
        {
            Projects = ["tests/A.csproj"],
            NoRestore = true,
            Framework = "net10.0",
            Loggers = ["trx", "console;verbosity=normal"],
            ResultsDirectory = "artifacts/test-results",
            Collect = ["XPlat Code Coverage"],
        };

        var (_, arguments) = Assert.Single(task.BuildCommands(NewContext()));

        Assert.Equal(
            ["test", "tests/A.csproj", "--configuration", "Release", "--no-restore", "--framework", "net10.0",
             "--logger", "trx", "--logger", "console;verbosity=normal", "--results-directory", "artifacts/test-results",
             "--collect", "XPlat Code Coverage"],
            arguments);
    }

    [Fact]
    public void Test_TakesLoggersAsAListInput()
    {
        var context = NewContext(new() { ["project"] = "a.csproj" }, new() { ["logger"] = ["trx"], ["collect"] = ["XPlat Code Coverage"] });

        var (_, arguments) = Assert.Single(new DotNetTestTask().BuildCommands(context));

        Assert.Equal(["test", "a.csproj", "--configuration", "Release", "--logger", "trx", "--collect", "XPlat Code Coverage"], arguments);
    }

    [Fact]
    public void Format_Defaults() =>
        Assert.Equal(["format"], new DotNetFormatTask().BuildArguments(NewContext()));

    [Fact]
    public void Format_VerifiesWithASeverity() =>
        Assert.Equal(
            ["format", "MyApp.slnx", "--verify-no-changes", "--severity", "warn"],
            new DotNetFormatTask().BuildArguments(NewContext(new() { ["project"] = "MyApp.slnx", ["verifyNoChanges"] = "true", ["severity"] = "warn" })));

    [Fact]
    public void ToolRestore_UsesTheGivenManifest()
    {
        Assert.Equal(["tool", "restore"], new DotNetToolRestoreTask().BuildArguments(NewContext()));
        Assert.Equal(["tool", "restore", "--tool-manifest", "build/tools.json"], new DotNetToolRestoreTask { ToolManifest = "build/tools.json" }.BuildArguments(NewContext()));
    }

    [Fact]
    public void WithDefaults_TurnsOffTheBannerUnlessTheStepSetsIt()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_NOLOGO") is not null)
        {
            return; // The machine's own setting wins, so there's nothing to add.
        }

        Assert.Equal("1", DotNetCli.WithDefaults(null)["DOTNET_NOLOGO"]);
        Assert.Equal("0", DotNetCli.WithDefaults(new Dictionary<string, string> { ["DOTNET_NOLOGO"] = "0" })["DOTNET_NOLOGO"]);
        Assert.Equal("x", DotNetCli.WithDefaults(new Dictionary<string, string> { ["OTHER"] = "x" })["OTHER"]);
    }

    private static StepContext NewContext(Dictionary<string, string>? inputs = null, Dictionary<string, IReadOnlyList<string>>? lists = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance },
        DisplayName = "dotnet",
        Inputs = inputs ?? [],
        ListInputs = lists ?? [],
    };
}
