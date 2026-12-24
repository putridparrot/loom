#:package LoomRunner.Core@0.14.0
#:package LoomRunner.Tasks@0.14.0
#:package LoomRunner.Tasks.DotNet@0.14.0

using Loom.Core;
using Loom.Tasks;
using Loom.Tasks.DotNet;

return await new Workflow("Orders")
    .WithVariable("db", "Host=localhost;Port=5433;Database=orders;Username=postgres;Password=local-only")

    .Target("build", t => t
        .Step("Build", new DotNetBuildTask { Project = "Orders.slnx" }))

    // These two don't depend on each other, so they run side by side.
    .Target("unit", t => t
        .DependsOn("build")
        .Step("Unit tests", new DotNetTestTask
        {
            Projects = ["tests/Orders.UnitTests/Orders.UnitTests.csproj"],
            NoBuild = true,
        }))

    .Target("integration", t => t
        .DependsOn("build")
        // Waits until the database's health check passes.
        .Step("Start the database", new DockerComposeUpTask { Services = ["db"] })
        .Step("Restore dotnet-ef", new DotNetToolRestoreTask())
        .Step("Apply migrations", new ExecTask
        {
            Command = "dotnet",
            Arguments = ["ef", "database", "update", "--project", "src/Orders.Api", "--connection", "$(db)"],
        })
        .Step("Integration tests", new DotNetTestTask
        {
            Projects = ["tests/Orders.IntegrationTests/Orders.IntegrationTests.csproj"],
            NoBuild = true,
            EnvironmentVariables = ["ConnectionStrings__Orders=$(db)"],
        }, timeout: TimeSpan.FromMinutes(5))
        // Runs whatever happened above, including Ctrl+C.
        .Finally(f => f
            .Step("Remove the database", new DockerComposeDownTask { Volumes = true })))

    .Target("test", t => t.DependsOn("unit", "integration"))
    .DefaultTarget("test")
    .RunAsync(args);
