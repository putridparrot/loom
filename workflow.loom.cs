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

using Loom.Core;
using Loom.Tasks;
using Loom.Tasks.DotNet;
using Loom.Tasks.Git;

return await new Workflow("Loom self-build")
    // Parameters are the values a run is given: --set, else the environment variable, else the
    // default. One with no default is required, and every missing one is reported up front.
    // "dotnet run workflow.loom.cs -- --list" shows them, along with the targets.
    .WithParameter("environment", "Which appsettings overlay to apply", defaultValue: "dev")
    // Azure Pipelines sets BUILD_REASON on every run; .github/workflows/ci.yml sets it too.
    .WithParameter("build_reason", "Why the build is running; PullRequest skips docker", fromEnvironment: "BUILD_REASON", defaultValue: "Manual")
    // Empty means the version in Directory.Build.props. CI sets LOOM_VERSION from a v* tag.
    .WithParameter("version", "Package version for pack (default: Directory.Build.props)", fromEnvironment: "LOOM_VERSION", defaultValue: "")
    // Only "publish" needs it, so it isn't required for every run; that step checks for it instead.
    .WithParameter("nuget_api_key", "nuget.org API key for publish", fromEnvironment: "NUGET_API_KEY", secret: true, defaultValue: "")
    .WithSecret("connection_string", "Server=localhost;Database=SampleApp;Trusted_Connection=True;")
    .WithVariable("allowed_hosts", "app.example.com,admin.example.com")
    .Target("transform", t => t
        .Description("Generate appsettings.json and web.config for the chosen environment into dist/")
        // Skipped when the inputs, these variables, the steps and the outputs are unchanged since
        // the last successful run (--force runs it anyway). The intermediate file isn't an input:
        // the finally step below deletes it.
        .Incremental(
            inputs: ["samples/appsettings*.json", "samples/web.config.scriban", "!samples/appsettings.generated.json"],
            outputs: ["dist/appsettings.json", "dist/web.$(environment).config"],
            variables: ["environment", "allowed_hosts", "connection_string"])
        .Step("Switch appsettings to $(environment)", new TransformConfigTask
        {
            Source = "samples/appsettings.json",
            Overlay = "samples/appsettings.$(environment).json",
            Output = "samples/appsettings.generated.json",
        })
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
        .Step("Render web.config for $(environment)", new RenderTemplateTask
        {
            Template = "samples/web.config.scriban",
            Output = "dist/web.$(environment).config",
        })
        // Finally steps run after the target's own steps, even if one of them failed.
        .Finally(f => f.Step("Remove the intermediate config", new DeleteFilesTask
        {
            From = "samples",
            Files = ["appsettings.generated.json"],
        })))
    .Target("build", t => t
        .Description("Build the solution in Release")
        // A step can compute a value at runtime and hand it to later steps via $(name) -
        // here, capturing "dotnet --version"'s output straight into a variable.
        .Step("Capture .NET SDK version", new ExecTask { Command = "dotnet", Arguments = ["--version"], CaptureStdoutAs = "dotnet_sdk_version" })
        .Step("Build Loom.slnx (SDK $(dotnet_sdk_version))", new DotNetBuildTask { Project = "Loom.slnx", Configuration = "Release" }))
    .Target("test", t => t
        .Description("Run every test project, in parallel")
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
            // A task per project, since each step sets its own Projects.
            project => new DotNetTestTask
            {
                Projects = [project],
                Configuration = "Release",
                // "build" already built everything; without this, the concurrent test runs would
                // each rebuild Loom.Core into the same output folder.
                NoBuild = true,
            }))
    .Target("package", t => t
        .Description("Zip dist/ into dist.zip")
        .Incremental(inputs: ["dist/**"], outputs: ["dist.zip"])
        .DependsOn("transform", "build")
        .Step("Archive dist/", new ZipTask { From = "dist", Output = "dist.zip" }))
    .Target("all", t => t.Description("Everything that runs without docker, helm or the network").DependsOn("transform", "test", "package"))
    .Target("pack", t => t
        .Description("Pack the LoomRunner.* NuGet packages into artifacts/packages")
        .Step("Clean artifacts/packages", new CleanDirectoryTask { Directories = ["artifacts/packages"] })
        .Step("Pack Loom.slnx", new DotNetPackTask
        {
            Project = "Loom.slnx",
            Configuration = "Release",
            Output = "artifacts/packages",
            Version = "$(version)",
        }))
    // Pushes what "pack" made; run "pack" first. CI packs in one job and publishes in another.
    .Target("publish", t => t
        .Description("Push artifacts/packages to nuget.org (needs NUGET_API_KEY)")
        .Step("Check for an API key", ctx =>
        {
            if (string.IsNullOrEmpty(ctx.Workflow.Variables["nuget_api_key"]))
            {
                throw new LoomTaskException("publish needs a nuget.org API key: set NUGET_API_KEY, or pass --set nuget_api_key=...");
            }
        })
        .Step("Push to nuget.org", new NuGetPushTask
        {
            Packages = ["artifacts/packages/*.nupkg"],
            Source = "https://api.nuget.org/v3/index.json",
            ApiKey = "$(nuget_api_key)",
            SkipDuplicate = true,
        }))
    // "docker" and "helm" aren't part of "all" - not every machine running this workflow has
    // docker or helm installed, so these only run when asked for by name.
    .Target("docker", t => t
        .Description("Build the sample docker image, unless building a pull request")
        // Mirrors a common real pipeline condition: don't push images built from a PR.
        // A skipped target isn't a failure - anything depending on "docker" still runs.
        .When(ctx => ctx.Variables["build_reason"] != "PullRequest")
        // Retries help here: pulling the base image is the one step in this workflow that
        // depends on the network, so a transient registry blip shouldn't fail the whole build.
        // The timeout bounds how long a stuck build/pull is allowed to hang before Loom kills
        // it and (thanks to retries) tries again.
        .Step("Build sample docker image", new DockerBuildTask
        {
            Dockerfile = "samples/Dockerfile",
            Context = "samples",
            Tags = ["loom-sample:$(environment)"],
            BuildArgs = ["APP_VERSION=$(environment)"],
        }, retries: 2, timeout: TimeSpan.FromMinutes(5)))
    .Target("helm", t => t
        .Description("Lint the sample Helm chart")
        // helm has no dedicated Loom task - "exec" runs it directly, same as any other CLI tool.
        .Step("Lint sample Helm chart", new ExecTask { Command = "helm", Arguments = ["lint", "samples/chart"] }))
    // "git" isn't part of "all" either - it needs network access to a real remote.
    .Target("git", t => t
        .Description("Clone a sample repo and create a branch (needs the network)")
        .Step("Clone a sample repo", new GitCloneTask
        {
            Repository = "https://github.com/octocat/Hello-World.git",
            Destination = "dist/hello-world",
            Depth = 1,
        })
        .Step("Create a local branch", new GitCheckoutTask { Directory = "dist/hello-world", Ref = "loom-demo", CreateBranch = true }))
    .DefaultTarget("all")
    .RunAsync(args);

