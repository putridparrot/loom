#:package LoomRunner.Core@0.14.0
#:package LoomRunner.Tasks@0.14.0
#:package LoomRunner.Tasks.DotNet@0.14.0
#:package LoomRunner.Tasks.Git@0.14.0
#:package LoomRunner.Tasks.GitHub@0.14.0

using Loom.Core;
using Loom.Tasks;
using Loom.Tasks.DotNet;
using Loom.Tasks.Git;
using Loom.Tasks.GitHub;

return await new Workflow("Acme.Json")
    .WithParameter("nuget_api_key", fromEnvironment: "NUGET_API_KEY", secret: true)
    .WithParameter("github_token", fromEnvironment: "GITHUB_TOKEN", secret: true)

    .Target("test", t => t
        .Step("Test", new DotNetTestTask
        {
            Projects = ["Acme.Json.slnx"],
            PublishResults = true,
            MinimumCoverage = "80",
        }))

    // v1.4.0 gives 1.4.0; three commits later gives 1.4.1-alpha.3.
    .Target("pack", t => t
        .DependsOn("test")
        .Step("Clean", new CleanDirectoryTask { Directories = ["artifacts"] })
        .Step("Version", new GitVersionTask())   // sets $(build_version)
        .Step("Pack $(build_version)", new DotNetPackTask
        {
            Project = "src/Acme.Json/Acme.Json.csproj",
            Output = "artifacts",
            Version = "$(build_version)",
        }))

    .Target("release", t => t
        .DependsOn("pack")
        .Requires("nuget_api_key", "github_token")
        .Step("Read the changelog", new ReleaseNotesTask { Version = "$(build_version)" })   // sets $(release_notes)
        .Step("Push to nuget.org", new NuGetPushTask
        {
            Packages = ["artifacts/*.nupkg"],
            Source = "https://api.nuget.org/v3/index.json",
            ApiKey = "$(nuget_api_key)",
            SkipDuplicate = true,
        }, retries: 2)
        .Step("GitHub release", new GitHubReleaseTask
        {
            Tag = "v$(build_version)",
            Notes = "$(release_notes)",
            Files = ["artifacts/*.nupkg"],
            Token = "$(github_token)",
        }))

    .DefaultTarget("test")
    .RunAsync(args);
