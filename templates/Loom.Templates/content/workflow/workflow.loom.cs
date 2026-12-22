// A Loom workflow for this repository. Run it with the .NET 10 SDK:
//
//   dotnet run workflow.loom.cs                              restore, build and test
//   dotnet run workflow.loom.cs -- --target pack             ... and pack into artifacts/packages
//   dotnet run workflow.loom.cs -- --set configuration=Debug
//   dotnet run workflow.loom.cs -- --list                    the targets and parameters
//   dotnet run workflow.loom.cs -- --dry-run                 what would run, without running it
//
// Every task and its options: https://github.com/putridparrot/loom
#:package LoomRunner.Core@LOOM_VERSION
#:package LoomRunner.Tasks@LOOM_VERSION
#:package LoomRunner.Tasks.DotNet@LOOM_VERSION

using Loom.Core;
using Loom.Tasks;
using Loom.Tasks.DotNet;

return await new Workflow("LoomApp")
    .WithParameter("configuration", "The build configuration", defaultValue: "Release")
    .Target("build", t => t
        .Description("Restore and build")
        .Step("Restore", new DotNetRestoreTask { Project = "SOLUTION_PATH" })
        .Step("Build", new DotNetBuildTask { Project = "SOLUTION_PATH", Configuration = "$(configuration)", NoRestore = true }))
    .Target("test", t => t
        .Description("Run the tests")
        .DependsOn("build")
        .Step("Test", new DotNetTestTask { Projects = ["SOLUTION_PATH"], Configuration = "$(configuration)", NoBuild = true }))
    .Target("pack", t => t
        .Description("Pack NuGet packages into artifacts/packages")
        .DependsOn("test")
        .Step("Clean artifacts/packages", new CleanDirectoryTask { Directories = ["artifacts/packages"] })
        .Step("Pack", new DotNetPackTask { Project = "SOLUTION_PATH", Configuration = "$(configuration)", Output = "artifacts/packages", NoBuild = true }))
    .DefaultTarget("test")
    .RunAsync(args);
