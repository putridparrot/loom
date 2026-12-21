using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.DotNet.Tests;

public class DotNetBuildOptionsTests
{
    [Fact]
    public void Properties_BecomeArguments() =>
        Assert.Equal(
            ["build", "App.csproj", "--configuration", "Debug", "--no-restore"],
            new DotNetBuildTask { Project = "App.csproj", Configuration = "Debug", NoRestore = true }.BuildArguments(NewContext()));

    [Fact]
    public void Inputs_BecomeTheSameArguments() =>
        Assert.Equal(
            ["build", "App.csproj", "--configuration", "Debug", "--no-restore"],
            new DotNetBuildTask().BuildArguments(NewContext(("Project", "App.csproj"), ("configuration", "Debug"), ("noRestore", "true"))));

    [Fact]
    public void Configuration_DefaultsToRelease() =>
        Assert.Equal(["build", "App.csproj", "--configuration", "Release"], new DotNetBuildTask { Project = "App.csproj" }.BuildArguments(NewContext()));

    [Fact]
    public void Properties_ExpandVariablesWhenTheStepRuns()
    {
        var task = new DotNetBuildTask { Project = "$(app).csproj" };
        var context = NewContext();
        context.Workflow.Variables["app"] = "First";
        Assert.Contains("First.csproj", task.BuildArguments(context));

        context.Workflow.Variables["app"] = "Second";
        Assert.Contains("Second.csproj", task.BuildArguments(context));
    }

    [Fact]
    public void Properties_ThrowForAnUndefinedVariable() =>
        Assert.Throws<LoomException>(() => new DotNetBuildTask { Project = "$(missing)" }.BuildArguments(NewContext()));

    [Fact]
    public void UnknownInput_IsReportedBeforeTheMissingRequiredOne()
    {
        var ex = Assert.Throws<LoomTaskException>(() => new DotNetBuildTask().BuildArguments(NewContext(("projct", "App.csproj"))));

        Assert.Contains("projct", ex.Message);
        Assert.Contains("Valid inputs: project, configuration, noRestore", ex.Message);
    }

    [Fact]
    public void SettingAnOptionBothWays_Throws()
    {
        Assert.Contains("both", Assert.Throws<LoomTaskException>(() =>
            new DotNetBuildTask { Project = "A" }.BuildArguments(NewContext(("project", "B")))).Message);
        Assert.Contains("both", Assert.Throws<LoomTaskException>(() =>
            new DotNetBuildTask { Project = "A", NoRestore = false }.BuildArguments(NewContext(("noRestore", "true")))).Message);
    }

    [Fact]
    public async Task Workflow_FailsForAnUnknownInput() =>
        Assert.Equal(1, await new Workflow("test")
            .Step("Build", new DotNetBuildTask { Project = "does-not-exist.csproj" }, s => s.Input("norestor", "true"))
            .RunAsync([]));

    private static StepContext NewContext(params (string Key, string Value)[] inputs) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = Directory.GetCurrentDirectory(), Logger = NullLogger.Instance },
        DisplayName = "dotnet-build",
        Inputs = inputs.ToDictionary(i => i.Key, i => i.Value, StringComparer.OrdinalIgnoreCase),
    };
}
