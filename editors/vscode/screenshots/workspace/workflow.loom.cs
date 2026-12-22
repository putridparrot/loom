#:package LoomRunner.Core@0.2.0
#:package LoomRunner.Tasks.DotNet@0.2.0

using Loom.Core;
using Loom.Tasks.DotNet;

return await new Workflow("MyApp")
    .WithParameter("configuration", "Build configuration", defaultValue: "Release")
    .Target("build", t => t
        .Description("Restore and build the solution")
        .Step("Build", new DotNetBuildTask { Project = "MyApp.slnx", Configuration = "$(configuration)" }))
    .Target("test", t => t
        .Description("Run the unit tests")
        .DependsOn("build")
        .Step("Test", new DotNetTestTask { Projects = ["tests/MyApp.Tests"], NoBuild = true }))
    .Target("pack", t => t
        .Description("Pack the NuGet packages into artifacts/")
        .DependsOn("test")
        .Step("Pack", new DotNetPackTask { Project = "src/MyApp", Output = "artifacts", NoBuild = true }))
    .DefaultTarget("test")
    .RunAsync(args);
