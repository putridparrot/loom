# Loom in Azure DevOps

A pipeline that builds and tests a .NET app, then builds its Docker image and pushes it to Azure
Container Registry (ACR). It runs as a service principal (SPN) and stores no password or secret
of its own.

| File | What it is |
| --- | --- |
| [`azure-pipelines.yml`](azure-pipelines.yml) | The pipeline: check out with tags, install .NET, run Loom inside `AzureCLI@2`. |
| [`workflow.loom.cs`](workflow.loom.cs) | The Loom workflow the pipeline runs, and that you can run locally. |
| [`Dockerfile`](Dockerfile) | The image, reading a package feed token as a build secret. |

Copy the three files to the root of your repository and change the names marked `yours`: the
solution and test project, the image name, the registry, the vault, and the service connection.

## What the workflow does

`dotnet run workflow.loom.cs -- --target ci` (the default) runs:

1. **version**: `git-version` works out the version from the nearest `v*` tag (`v1.2.3` gives
   `1.2.3`; five commits later gives `1.2.4-alpha.5`), and `ci-build-number` makes it the
   pipeline run's name.
2. **build** and **test**: `dotnet-build`, then `dotnet-test`, which publishes the results to the
   run's Tests tab and the code coverage to its Code Coverage tab, failed tests or not. Coverage
   needs the `coverlet.collector` package in the test project.
3. **image**: `azure-keyvault-secret` reads the package feed token from Key Vault into a secret
   variable, `acr-login` logs Docker in to the registry with a short-lived token, and
   `docker-build` and `docker-push` tag the image with the version and `latest`. Then
   `ci-build-tag` tags the run `image`, to filter runs by or trigger a release pipeline on.

`image` depends on `test`, so an image is only pushed once the tests pass. `--target image` still
runs the build and tests first; `--skip test` leaves them out.

When the run finishes, its Extensions tab has a summary: a table of the test results, the
coverage per assembly, and each target's result and time, with any failed steps.

## Set-up in Azure

1. **A service connection.** In Project settings > Service connections, add an *Azure Resource
   Manager* connection for your build SPN. Workload identity federation is the recommended kind: no
   secret to store or rotate. Put its name in `azureSubscription` in `azure-pipelines.yml`.
2. **Push to the registry.** Give the SPN the `AcrPush` role on the registry.
3. **Read the vault.** Give the SPN the `Key Vault Secrets User` role on the vault (or a `get`
   secret access policy, if the vault uses access policies), and add the secret
   `package-feed-token`. A build that needs no feed token can drop the "Read the package feed
   token" step and `Secrets` from the workflow, and the mount from the Dockerfile.

In the Dockerfile, the token is the environment variable `FEED_TOKEN` for the `dotnet publish`
line only. A `nuget.config` can use it as the password of a private feed, e.g.
`<add key="ClearTextPassword" value="%FEED_TOKEN%" />` under `packageSourceCredentials`.

## Running it locally

Signed in to Azure as yourself (`az login`), with rights to the registry and vault:

```sh
dotnet run workflow.loom.cs -- --list
dotnet run workflow.loom.cs -- --target test
dotnet run workflow.loom.cs -- --set acr_name=myregistry --set key_vault=my-vault
```

`acr_name` and `key_vault` are only needed by `image`, so `--target test` runs without them.

## Without AzureCLI@2

To run Loom from a plain `script` step, sign `az` in first with `azure-login`. A pipeline secret
variable reaches a script only when mapped into its environment:

```yaml
- script: dotnet run workflow.loom.cs -- --target ci
  env:
    SPN_SECRET: $(spnSecret)   # a secret pipeline variable
```

```csharp
.WithParameter("spn_secret", fromEnvironment: "SPN_SECRET", secret: true)
...
.Step("Sign in to Azure", new AzureLoginTask
{
    ClientId = "00000000-0000-0000-0000-000000000000",   // yours: the SPN's application id
    TenantId = "00000000-0000-0000-0000-000000000000",   // yours
    ClientSecret = "$(spn_secret)",
})
```

## Building the image in ACR: no Docker on the agent

`acr-build` uploads the build context and has ACR build and push the image, so the agent needs no
Docker daemon and no `acr-login`. It replaces the "Log in", "Build the image" and "Push the image"
steps:

```csharp
.Step("Build and push in $(acr_name)", new AcrBuildTask
{
    Registry = "$(acr_name)",
    Tags = [Image + ":$(build_version)", Image + ":latest"],
    BuildArgs = ["VERSION=$(build_version)"],
    SecretBuildArgs = ["FEED_TOKEN=$(feed_token)"],   // kept out of ACR's build log
})
```

ACR's builds don't take build secrets, so the Dockerfile reads the token as a build argument
instead: `ARG FEED_TOKEN` in the `build` stage, and `RUN dotnet publish ...` without the mount. The
final stage starts from a fresh `aspnet` image and copies only `/app`, so the token isn't in the
image that's pushed. The SPN also needs to run ACR tasks on the registry, which `AcrPush` doesn't
allow: give it `Contributor` on the registry, or a narrower role that can.

## Cleaning up old images

Every run pushes a new tag. `acr-clean-tags` at the end of `image` keeps the registry tidy; try it
with `DryRun = true` first, which lists what would go:

```csharp
.Step("Clean up old images", new AcrCleanTagsTask
{
    Registry = "$(acr_name)",
    Repositories = [Image],
    Keep = 20,
    KeepTags = ["latest"],
    DeleteImages = true,
})
```

It needs the `AcrPull` and `AcrDelete` roles on the registry as well as `AcrPush`.

## Pushing packages to Azure Artifacts

Add Microsoft's `NuGetAuthenticate@1` step before the Loom step: it lets `dotnet nuget push` use the
pipeline's own identity. Then push with any API key, which Azure Artifacts ignores:

```csharp
.Step("Push packages", new NuGetPushTask
{
    Packages = ["artifacts/packages/*.nupkg"],
    Source = "https://pkgs.dev.azure.com/my-org/_packaging/my-feed/nuget/v3/index.json",   // yours
    ApiKey = "az",
})
```

The pipeline's build service needs the *Feed Publisher (Contributor)* role on the feed.
