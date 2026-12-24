#:package LoomRunner.Core@0.12.0
#:package LoomRunner.Tasks@0.12.0
#:package LoomRunner.Tasks.Git@0.12.0

using Loom.Core;
using Loom.Tasks;
using Loom.Tasks.Git;

const string Image = "ghcr.io/acme/shop";

return await new Workflow("Shop")
    .WithParameter("registry_user", fromEnvironment: "REGISTRY_USER")
    .WithParameter("registry_token", fromEnvironment: "REGISTRY_TOKEN", secret: true)
    .WithParameter("version", "The version to put into production, e.g. 1.4.0")

    .Target("image", t => t
        .Requires("registry_user", "registry_token")
        .Step("Version", new GitVersionTask())
        .Step("Build the image", new DockerBuildTask { Tags = [Image + ":$(build_version)"] })
        .Step("Log in", new DockerLoginTask
        {
            Registry = "ghcr.io",
            Username = "$(registry_user)",
            Password = "$(registry_token)",
        })
        .Step("Push", new DockerPushTask { Tags = [Image + ":$(build_version)"] }, retries: 2))

    .Target("staging", t => t
        .DependsOn("image")
        .Step("Deploy", Deploy("staging", "$(build_version)"))
        .Step("Check it's up", Healthy("https://staging.shop.example/health")))

    // The image staging has been running, not a new build.
    .Target("production", t => t
        .Requires("version")
        .RequireConfirmation("Put $(version) into production?")
        .Step("Deploy", Deploy("production", "$(version)"))
        .Step("Check it's up", Healthy("https://shop.example/health")))

    .DefaultTarget("staging")
    .RunAsync(args);

// It's C#, so steps you repeat can be a function.
static ITask Deploy(string environment, string version) => new ExecTask
{
    Command = "helm",
    Arguments =
    [
        "upgrade", "--install", "shop", "deploy/chart", "--wait",
        "--namespace", environment,
        "--values", $"deploy/{environment}.yaml",
        "--set", $"image.tag={version}",
    ],
};

static ITask Healthy(string url) => new WaitForHttpTask { Url = url, TimeoutSeconds = 120 };
