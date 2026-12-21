using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.DotNet.Tests;

public sealed class DotNetPackagingTaskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-dotnet-pack-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A build server may still hold a file for a moment; the temp folder is cleaned up eventually.
        }
    }

    [Fact]
    public void Restore_DefaultsToTheWorkingDirectory()
    {
        Assert.Equal(["restore"], new DotNetRestoreTask().BuildArguments(NewContext()));
        Assert.Equal(["restore", "App.slnx", "--locked-mode"], new DotNetRestoreTask { Project = "App.slnx", LockedMode = true }.BuildArguments(NewContext()));
    }

    [Fact]
    public void Pack_BuildsEveryOption()
    {
        var context = NewContext();
        context.Workflow.Variables["version"] = "1.2.3";
        var task = new DotNetPackTask
        {
            Project = "Lib.csproj",
            Output = "artifacts",
            Version = "$(version)",
            IncludeSymbols = true,
            NoBuild = true,
            NoRestore = true,
        };

        Assert.Equal(
            ["pack", "Lib.csproj", "--configuration", "Release", "--output", "artifacts", "-p:Version=1.2.3", "--include-symbols", "--no-build", "--no-restore"],
            task.BuildArguments(context));
    }

    [Theory]
    [InlineData(null, new[] { "publish", "App.csproj", "--configuration", "Release" })]
    [InlineData(true, new[] { "publish", "App.csproj", "--configuration", "Release", "--self-contained" })]
    [InlineData(false, new[] { "publish", "App.csproj", "--configuration", "Release", "--no-self-contained" })]
    public void Publish_SelfContainedHasThreeStates(bool? selfContained, string[] expected) =>
        Assert.Equal(expected, new DotNetPublishTask { Project = "App.csproj", SelfContained = selfContained }.BuildArguments(NewContext()));

    [Fact]
    public void Publish_TakesInputsToo() =>
        Assert.Equal(
            ["publish", "App.csproj", "--configuration", "Debug", "--output", "out", "--runtime", "linux-x64", "--framework", "net10.0", "--no-self-contained", "--no-build"],
            new DotNetPublishTask().BuildArguments(NewContext(new()
            {
                ["project"] = "App.csproj",
                ["configuration"] = "Debug",
                ["output"] = "out",
                ["runtime"] = "linux-x64",
                ["framework"] = "net10.0",
                ["selfContained"] = "false",
                ["noBuild"] = "true",
            })));

    [Fact]
    public void NuGetPush_OneCommandPerMatchingPackage()
    {
        Directory.CreateDirectory(Path.Combine(_root, "a"));
        File.WriteAllText(Path.Combine(_root, "a", "x.nupkg"), "");
        File.WriteAllText(Path.Combine(_root, "a", "y.nupkg"), "");
        var task = new NuGetPushTask { Packages = ["a/*.nupkg", "b.nupkg"], Source = "https://example.com/feed", ApiKey = "key", SkipDuplicate = true };

        var commands = task.BuildCommands(NewContext());

        Assert.Equal(
            [
                ["nuget", "push", Path.Combine(_root, "a", "x.nupkg"), "--source", "https://example.com/feed", "--api-key", "key", "--skip-duplicate"],
                ["nuget", "push", Path.Combine(_root, "a", "y.nupkg"), "--source", "https://example.com/feed", "--api-key", "key", "--skip-duplicate"],
                ["nuget", "push", Path.Combine(_root, "b.nupkg"), "--source", "https://example.com/feed", "--api-key", "key", "--skip-duplicate"],
            ],
            commands);
    }

    [Fact]
    public void NuGetPush_FailsWhenAPatternMatchesNothing() =>
        Assert.Contains("no package matches 'missing/*.nupkg'", Assert.Throws<LoomTaskException>(() =>
            new NuGetPushTask { Packages = ["missing/*.nupkg"], Source = "feed" }.BuildCommands(NewContext())).Message);

    [Fact]
    public void NuGetPush_RequiresASource() =>
        Assert.Contains("'source'", Assert.Throws<LoomTaskException>(() => new NuGetPushTask { Packages = ["a.nupkg"] }.BuildCommands(NewContext())).Message);

    [Theory]
    [MemberData(nameof(AllTasks))]
    public async Task EveryDotNetTask_RejectsAnUnknownInputBeforeRunning(ITask task) =>
        Assert.Contains("unknown input(s): bogus", (await Assert.ThrowsAsync<LoomTaskException>(() =>
            task.ExecuteAsync(NewContext(new() { ["bogus"] = "x" }), CancellationToken.None))).Message);

    public static TheoryData<ITask> AllTasks() =>
        [new DotNetRestoreTask(), new DotNetBuildTask(), new DotNetTestTask(), new DotNetPackTask(), new DotNetPublishTask(), new NuGetPushTask()];

    [Fact]
    public async Task PackThenPush_ToALocalFolderFeed()
    {
        File.WriteAllText(Path.Combine(_root, "Tiny.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <PackageId>Loom.Test.Tiny</PackageId>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(_root, "Tiny.cs"), "namespace Tiny; public static class Marker { }");
        Directory.CreateDirectory(Path.Combine(_root, "feed"));

        await new DotNetPackTask { Project = "Tiny.csproj", Output = "artifacts", Version = "1.2.3", EnvironmentVariables = ["DOTNET_CLI_TELEMETRY_OPTOUT=1"] }
            .ExecuteAsync(NewContext(), CancellationToken.None);
        Assert.True(File.Exists(Path.Combine(_root, "artifacts", "Loom.Test.Tiny.1.2.3.nupkg")));

        await new NuGetPushTask { Packages = ["artifacts/*.nupkg"], Source = Path.Combine(_root, "feed") }
            .ExecuteAsync(NewContext(), CancellationToken.None);
        Assert.Contains(Directory.EnumerateFiles(Path.Combine(_root, "feed"), "*.nupkg", SearchOption.AllDirectories),
            path => Path.GetFileName(path).Equals("loom.test.tiny.1.2.3.nupkg", StringComparison.OrdinalIgnoreCase));
    }

    private StepContext NewContext(Dictionary<string, string>? inputs = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance },
        DisplayName = "dotnet",
        Inputs = inputs ?? [],
    };
}
