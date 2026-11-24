// NOTE: this file uses "#:project" (a source reference) because it builds Loom from its
// own source - it's the one workflow that can't depend on Loom.Core/Loom.Tasks as compiled
// packages, since this is what builds them in the first place. If you're writing a
// workflow for your OWN project, don't copy this pattern: you won't have Loom's csproj
// files sitting next to yours, and you shouldn't need them. Copy samples/consumer/workflow.loom.cs
// instead - it references Loom via "#:package" (compiled NuGet packages), exactly like any
// other dependency, with no source checkout required.
#:project src/Loom.Core/Loom.Core.csproj
#:project src/Loom.Tasks/Loom.Tasks.csproj
#:project src/Loom.Tasks.DotNet/Loom.Tasks.DotNet.csproj
#:project src/Loom.Tasks.Git/Loom.Tasks.Git.csproj

using System.IO.Compression;
using Loom.Core;
using Loom.Tasks;
using Loom.Tasks.DotNet;
using Loom.Tasks.Git;
using Microsoft.Extensions.Logging;

return await new Workflow("Loom self-build")
    .WithVariable("environment", "dev")
    .WithSecret("connection_string", "Server=localhost;Database=SampleApp;Trusted_Connection=True;")
    .WithVariable("allowed_hosts", "app.example.com,admin.example.com")
    .WithVariable("build_reason", "Manual")
    .Target("transform", t => t
        .Step("Switch appsettings to $(environment)", new TransformConfigTask(), s => s
            .Input("source", "samples/appsettings.json")
            .Input("overlay", "samples/appsettings.$(environment).json")
            .Input("output", "samples/appsettings.generated.json"))
        .Step("Copy generated config into dist/", ctx =>
        {
            var dist = Path.Combine(ctx.Workflow.WorkingDirectory, "dist");
            Directory.CreateDirectory(dist);
            File.Copy(
                Path.Combine(ctx.Workflow.WorkingDirectory, "samples", "appsettings.generated.json"),
                Path.Combine(dist, "appsettings.json"),
                overwrite: true);
        })
        // web.config isn't JSON, and needs a conditional + a loop over allowed_hosts - a job
        // for a real template engine (Scriban) rather than transform-config's JSON merge.
        .Step("Render web.config for $(environment)", new RenderTemplateTask(), s => s
            .Input("template", "samples/web.config.scriban")
            .Input("output", "dist/web.$(environment).config")))
    .Target("build", t => t
        // A step can compute a value at runtime and hand it to later steps via $(name) -
        // here, capturing "dotnet --version"'s output straight into a variable.
        .Step("Capture .NET SDK version", new ExecTask(), s => s
            .Input("command", "dotnet")
            .Input("arguments", "--version")
            .Input("captureStdoutAs", "dotnet_sdk_version"))
        .Step("Build Loom.slnx (SDK $(dotnet_sdk_version))", new DotNetBuildTask(), s => s
            .Input("project", "Loom.slnx")
            .Input("configuration", "Release")))
    .Target("test", t => t
        .DependsOn("build")
        // ForEach generates one real step per project - each shows up on its own in
        // --dry-run and can be targeted with --step - and .Parallel() runs them concurrently
        // since the test projects don't touch each other's output.
        .Parallel()
        .ForEach(
            [
                "tests/Loom.Core.Tests/Loom.Core.Tests.csproj",
                "tests/Loom.Cli.Tests/Loom.Cli.Tests.csproj",
                "tests/Loom.Tasks.Tests/Loom.Tasks.Tests.csproj",
                "tests/Loom.Tasks.DotNet.Tests/Loom.Tasks.DotNet.Tests.csproj",
                "tests/Loom.Tasks.Git.Tests/Loom.Tasks.Git.Tests.csproj",
            ],
            project => $"Test {Path.GetFileNameWithoutExtension(project)}",
            new DotNetTestTask(),
            (project, s) => s.Input("project", project)
                .Input("configuration", "Release")
                // "build" already built everything; without this, the concurrent test runs would
                // each rebuild Loom.Core into the same output folder.
                .Input("noBuild", "true")))
    .Target("package", t => t
        .DependsOn("transform", "build")
        .Step("Archive dist/", new ArchiveTask(), s => s
            .Input("directory", "dist")
            .Input("destination", "dist.zip")))
    .Target("all", t => t.DependsOn("transform", "test", "package"))
    // "docker" and "helm" aren't part of "all" - not every machine running this workflow has
    // docker or helm installed, so these only run when asked for by name.
    .Target("docker", t => t
        // Mirrors a common real pipeline condition: don't push images built from a PR.
        // A skipped target isn't a failure - anything depending on "docker" still runs.
        .When(ctx => ctx.Variables["build_reason"] != "PullRequest")
        // Retries help here: pulling the base image is the one step in this workflow that
        // depends on the network, so a transient registry blip shouldn't fail the whole build.
        // The timeout bounds how long a stuck build/pull is allowed to hang before Loom kills
        // it and (thanks to retries) tries again.
        .Step("Build sample docker image", new DockerBuildTask(), s => s
            .Input("dockerfile", "samples/Dockerfile")
            .Input("context", "samples")
            .Input("tag", "loom-sample:$(environment)")
            .Input("buildArgs", "APP_VERSION=$(environment)"), retries: 2, timeout: TimeSpan.FromMinutes(5)))
    .Target("helm", t => t
        // helm has no dedicated Loom task - "exec" runs it directly, same as any other CLI tool.
        .Step("Lint sample Helm chart", new ExecTask(), s => s
            .Input("command", "helm")
            .Input("arguments", "lint samples/chart")))
    // "git" isn't part of "all" either - it needs network access to a real remote.
    .Target("git", t => t
        .Step("Clone a sample repo", new GitCloneTask(), s => s
            .Input("repository", "https://github.com/octocat/Hello-World.git")
            .Input("destination", "dist/hello-world")
            .Input("depth", "1"))
        .Step("Create a local branch", new GitCheckoutTask(), s => s
            .Input("directory", "dist/hello-world")
            .Input("ref", "loom-demo")
            .Input("createBranch", "true")))
    .DefaultTarget("all")
    .RunAsync(args);

// A one-off task defined right alongside the workflow that uses it, per Loom.Core's ITask
// interface. There's no need to add this to Loom.Tasks unless it turns out to be reusable
// across projects - a workflow file can define and use its own tasks directly.
sealed class ArchiveTask : ITask
{
    public string Name => "archive";

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(context.Workflow.WorkingDirectory, context.GetRequiredInput("directory"));
        var destination = Path.Combine(context.Workflow.WorkingDirectory, context.GetRequiredInput("destination"));

        if (File.Exists(destination))
        {
            File.Delete(destination);
        }

        ZipFile.CreateFromDirectory(directory, destination);
        context.Workflow.Logger.LogInformation("Archived '{Directory}' -> '{Destination}'", directory, destination);
        return Task.CompletedTask;
    }
}
