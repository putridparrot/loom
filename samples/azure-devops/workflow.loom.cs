// A Loom workflow for an Azure DevOps pipeline that builds and tests a .NET app, then builds its
// Docker image and pushes it to Azure Container Registry. Copy this file, azure-pipelines.yml
// and the Dockerfile to the root of your repository, change the names marked "yours", and see
// README.md beside them for the Azure set-up.
//
// Run it locally the same way the pipeline does (signed in with "az login" as yourself):
//   dotnet run workflow.loom.cs -- --target test
//   dotnet run workflow.loom.cs -- --target image --set acr_name=myregistry --set key_vault=my-vault
//   dotnet run workflow.loom.cs -- --list
#:package LoomRunner.Core@0.7.0
#:package LoomRunner.Tasks@0.7.0
#:package LoomRunner.Tasks.DotNet@0.7.0
#:package LoomRunner.Tasks.Git@0.7.0
#:package LoomRunner.Tasks.Azure@0.7.0

using Loom.Core;
using Loom.Tasks;
using Loom.Tasks.Azure;
using Loom.Tasks.DotNet;
using Loom.Tasks.Git;

const string Solution = "MyApp.slnx";                                   // yours
const string TestProject = "tests/MyApp.Tests/MyApp.Tests.csproj";       // yours
const string Image = "myapp";                                           // yours: the repository in the registry

return await new Workflow("MyApp")
    // The pipeline sets these as variables (see azure-pipelines.yml); locally, use --set.
    .WithParameter("acr_name", "The Azure Container Registry's name, e.g. myregistry", fromEnvironment: "ACR_NAME")
    .WithParameter("key_vault", "The Key Vault holding the build's secrets", fromEnvironment: "KEY_VAULT_NAME")

    // 1.2.3 for a commit tagged v1.2.3, else e.g. 1.2.4-alpha.5: 5 commits after v1.2.3. In Azure
    // Pipelines it also becomes the run's name, $(Build.BuildNumber).
    .Target("version", t => t
        .Description("Work out the version and make it the pipeline run's build number")
        .Step("Version", new GitVersionTask())
        .Step("Build number $(build_version)", new CiBuildNumberTask { Number = "$(build_version)" }))

    .Target("build", t => t
        .Description("Build the solution")
        .DependsOn("version")
        .Step("Build $(build_version)", new DotNetBuildTask
        {
            Project = Solution,
            Configuration = "Release",
            // MSBuild reads environment variables as properties, so the assemblies get the version.
            EnvironmentVariables = ["Version=$(build_version)"],
        }))

    .Target("test", t => t
        .Description("Run the tests, writing .trx results for the pipeline's Tests tab")
        .DependsOn("build")
        .Step("Test", new DotNetTestTask
        {
            Projects = [TestProject],
            NoBuild = true,
            // azure-pipelines.yml publishes these with PublishTestResults@2. From Loom 0.8.0,
            // PublishResults = true publishes them itself, and that step can go.
            Loggers = ["trx"],
            ResultsDirectory = "artifacts/test-results",
        }))

    .Target("image", t => t
        .Description("Build the Docker image and push it to Azure Container Registry, once the tests pass")
        .DependsOn("test")
        .Requires("acr_name", "key_vault")
        // As whoever az is signed in as: in the pipeline, the AzureCLI@2 step's service connection.
        // The variable is made a secret, so the token is redacted wherever Loom logs.
        .Step("Read the package feed token", new KeyVaultSecretTask
        {
            Vault = "$(key_vault)",
            SecretName = "package-feed-token",                           // yours, or leave out the step and the secret below
            Variable = "feed_token",
        })
        .Step("Log in to $(acr_name)", new AcrLoginTask { Registry = "$(acr_name)" })
        .Step("Build the image", new DockerBuildTask
        {
            Tags = ["$(acr_name).azurecr.io/" + Image + ":$(build_version)", "$(acr_name).azurecr.io/" + Image + ":latest"],
            BuildArgs = ["VERSION=$(build_version)"],
            // Read in the Dockerfile with RUN --mount=type=secret; unlike a build argument, it
            // isn't kept in the image.
            Secrets = ["id=feed_token,value=$(feed_token)"],
        })
        .Step("Push the image", new DockerPushTask
        {
            Tags = ["$(acr_name).azurecr.io/" + Image + ":$(build_version)", "$(acr_name).azurecr.io/" + Image + ":latest"],
        }))

    .Target("ci", t => t
        .Description("What the pipeline runs: build, test, then build and push the image")
        .DependsOn("image"))
    .DefaultTarget("ci")
    .RunAsync(args);
