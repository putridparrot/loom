using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.Azure;

/// <summary>
/// Builds an image in an Azure Container Registry and pushes it there (<c>az acr build</c>): the
/// build context is uploaded and ACR runs the build, so the agent needs no Docker daemon, and no
/// <c>acr-login</c> first. It runs as whoever the Azure CLI is signed in as (<c>azure-login</c>,
/// Azure Pipelines' <c>AzureCLI@2</c>, a managed identity, or you). The build's log is streamed
/// into the step's. Tags, build arguments and the Dockerfile are given as for <c>docker-build</c>.
/// </summary>
[TaskDescription("Builds an image in an Azure Container Registry and pushes it there (az acr build), so the agent needs no Docker daemon. Runs as the Azure CLI's signed-in identity and streams ACR's build log.")]
public sealed class AcrBuildTask : ITask, IRunsPrograms
{
    public string Name => "acr-build";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["az"];

    /// <summary>The registry's name, e.g. <c>myregistry</c>, or its login server, <c>myregistry.azurecr.io</c>. Required.</summary>
    [TaskInput(Required = true, Description = "The registry's name, e.g. myregistry, or its login server, myregistry.azurecr.io.")]
    public InputString Registry { get; init; }

    /// <summary>
    /// The images to tag, one <c>--image</c> each, e.g. <c>app:1.2</c> and <c>app:latest</c>. Required.
    /// A name may start with the registry's login server, as for <c>docker-build</c>: that part is
    /// dropped, since ACR names images within the registry. The input is named <c>tag</c>.
    /// </summary>
    [TaskInput(Name = "tag", Required = true, Description = "The image names and tags, one --image each, e.g. app:1.2. A name may start with the registry's login server (myregistry.azurecr.io/app:1.2), as for docker-build.")]
    public IReadOnlyList<InputString>? Tags { get; init; }

    /// <summary>Defaults to <c>Dockerfile</c> in the context.</summary>
    [TaskInput(Description = "The Dockerfile. Defaults to Dockerfile in the build context.")]
    public InputString Dockerfile { get; init; }

    /// <summary>The build context directory, uploaded to ACR (its <c>.dockerignore</c> is honoured). Defaults to <c>.</c>.</summary>
    [TaskInput(Description = "The build context directory, uploaded to ACR; its .dockerignore is honoured. Defaults to the working directory (.).")]
    public InputString Context { get; init; }

    /// <summary>A multi-stage build target.</summary>
    [TaskInput(Description = "The stage to build in a multi-stage Dockerfile.")]
    public InputString Target { get; init; }

    /// <summary>For example <c>linux/amd64</c> or <c>linux/arm64</c>.</summary>
    [TaskInput(Description = "The platform to build for, e.g. linux/amd64 or linux/arm64.")]
    public InputString Platform { get; init; }

    /// <summary><c>KEY=VALUE</c> items, one <c>--build-arg</c> each.</summary>
    [TaskInput(Description = "KEY=VALUE items, one --build-arg each.")]
    public IReadOnlyList<InputString>? BuildArgs { get; init; }

    /// <summary>
    /// <c>KEY=VALUE</c> items, one <c>--secret-build-arg</c> each, whose values ACR keeps out of its
    /// build log. Like any build argument, the value can still end up in the image if the Dockerfile
    /// writes it into a layer.
    /// </summary>
    [TaskInput(Description = "KEY=VALUE items, one --secret-build-arg each: ACR keeps their values out of its build log.")]
    public IReadOnlyList<InputString>? SecretBuildArgs { get; init; }

    /// <summary>Defaults to false.</summary>
    [TaskInput(Description = "Build without using cached layers. Defaults to false.")]
    public bool? NoCache { get; init; }

    /// <summary>Build without pushing, e.g. to check a pull request's Dockerfile builds. Defaults to false.</summary>
    [TaskInput(Description = "Build without pushing the image, e.g. to check that a pull request still builds. Defaults to false.")]
    public bool? NoPush { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>az</c>, e.g. <c>AZURE_CONFIG_DIR=...</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for az, e.g. AZURE_CONFIG_DIR.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = Options(context);
        var arguments = BuildArguments(context, options);
        WarnAboutSecretBuildArgs(context, options);

        await ProcessRunner.RunCheckedAsync(
            context,
            "az acr build",
            "az",
            arguments,
            new ProcessRunOptions
            {
                EnvironmentVariables = options.GetEnvironment("environmentVariables", EnvironmentVariables),
                StandardErrorIsProgress = true,
            },
            cancellationToken).ConfigureAwait(false);

        var noPush = options.GetBool("noPush", NoPush);
        context.Workflow.Logger.LogInformation(
            noPush ? "Built {Images} in {Registry}, without pushing." : "Built and pushed {Images} to {Registry}.",
            string.Join(", ", Images(context, options)),
            RegistryName(context, options));
    }

    private static TaskOptions Options(StepContext context) =>
        new(context, "registry", "tag", "dockerfile", "context", "target", "platform", "buildArgs", "secretBuildArgs", "noCache", "noPush", "environmentVariables");

    /// <summary>Separated from <see cref="ExecuteAsync"/> so it can be unit tested without the real az CLI.</summary>
    internal List<string> BuildArguments(StepContext context, TaskOptions options)
    {
        var arguments = new List<string> { "acr", "build", "--registry", RegistryName(context, options) };

        foreach (var image in Images(context, options))
        {
            arguments.Add("--image");
            arguments.Add(image);
        }

        if (options.GetOptional("dockerfile", Dockerfile) is { } dockerfile)
        {
            arguments.Add("--file");
            arguments.Add(dockerfile);
        }

        if (options.GetOptional("target", Target) is { } target)
        {
            arguments.Add("--target");
            arguments.Add(target);
        }

        if (options.GetOptional("platform", Platform) is { } platform)
        {
            arguments.Add("--platform");
            arguments.Add(platform);
        }

        foreach (var buildArg in KeyValues(context, options, "buildArgs", BuildArgs))
        {
            arguments.Add("--build-arg");
            arguments.Add(buildArg);
        }

        foreach (var secretBuildArg in KeyValues(context, options, "secretBuildArgs", SecretBuildArgs))
        {
            arguments.Add("--secret-build-arg");
            arguments.Add(secretBuildArg);
        }

        if (options.GetBool("noCache", NoCache))
        {
            arguments.Add("--no-cache");
        }

        if (options.GetBool("noPush", NoPush))
        {
            arguments.Add("--no-push");
        }

        arguments.Add(options.Get("context", Context, "."));
        return arguments;
    }

    /// <summary>az takes the registry's name; a login server's first label is that name.</summary>
    private string RegistryName(StepContext context, TaskOptions options)
    {
        var registry = options.GetRequired("registry", Registry).Trim();
        var name = registry.Split('.')[0];
        return name.Length > 0
            ? name
            : throw new LoomTaskException($"Step '{context.DisplayName}': '{registry}' isn't a registry name or login server.");
    }

    /// <summary>The image names within the registry: a leading login server of this registry is dropped.</summary>
    private List<string> Images(StepContext context, TaskOptions options)
    {
        var registry = RegistryName(context, options);
        var images = new List<string>();
        foreach (var tag in options.GetRequiredList("tag", Tags))
        {
            var slash = tag.IndexOf('/');
            if (slash > 0 && tag[..slash].Contains('.'))
            {
                var host = tag[..slash];
                if (!string.Equals(host.Split('.')[0], registry, StringComparison.OrdinalIgnoreCase))
                {
                    throw new LoomTaskException(
                        $"Step '{context.DisplayName}': image '{tag}' names the registry '{host}', but this builds in '{registry}'. Give the name without it, e.g. '{tag[(slash + 1)..]}'.");
                }

                images.Add(tag[(slash + 1)..]);
            }
            else
            {
                images.Add(tag);
            }
        }

        return images;
    }

    private static IReadOnlyList<string> KeyValues(StepContext context, TaskOptions options, string name, IReadOnlyList<InputString>? property)
    {
        var items = options.GetList(name, property);
        foreach (var item in items)
        {
            if (item.IndexOf('=') <= 0)
            {
                // Only the part before any '=' could be quoted, and there is none: say nothing of the value.
                throw new LoomTaskException($"Step '{context.DisplayName}': every item of '{name}' must be KEY=VALUE.");
            }
        }

        return items;
    }

    /// <summary>A plain build argument's value is in ACR's build log, and the image's history.</summary>
    private void WarnAboutSecretBuildArgs(StepContext context, TaskOptions options)
    {
        var secretValues = context.Workflow.Variables
            .Where(variable => variable.Value.Length >= 4 && context.Workflow.IsSecret(variable.Key))
            .Select(variable => variable.Value)
            .ToList();
        if (secretValues.Count == 0)
        {
            return;
        }

        foreach (var buildArg in options.GetList("buildArgs", BuildArgs))
        {
            if (secretValues.Any(value => buildArg.Contains(value, StringComparison.Ordinal)))
            {
                var separator = buildArg.IndexOf('=');
                context.Workflow.Logger.LogWarning(
                    "Build argument '{Name}' holds a secret, and ACR shows build arguments in its build log. Pass it with 'secretBuildArgs' instead.",
                    separator > 0 ? buildArg[..separator] : buildArg);
            }
        }
    }
}
