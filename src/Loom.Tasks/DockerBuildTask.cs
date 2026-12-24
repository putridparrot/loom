using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>Runs <c>docker build</c> to produce an image.</summary>
[TaskDescription("Runs docker build to produce an image.")]
public sealed class DockerBuildTask : ITask, IRunsPrograms
{
    public string Name => "docker-build";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["docker"];

    /// <summary>Defaults to <c>Dockerfile</c>.</summary>
    [TaskInput(Description = "The Dockerfile. Defaults to Dockerfile.")]
    public InputString Dockerfile { get; init; }

    /// <summary>The build context directory. Defaults to <c>.</c>.</summary>
    [TaskInput(Description = "The build context directory. Defaults to the working directory (.).")]
    public InputString Context { get; init; }

    /// <summary>One <c>--tag</c> each. Required. The input is named <c>tag</c>.</summary>
    [TaskInput(Name = "tag", Required = true, Description = "The image names and tags, one --tag each, e.g. myregistry.azurecr.io/app:1.2.")]
    public IReadOnlyList<InputString>? Tags { get; init; }

    /// <summary>A multi-stage build target.</summary>
    [TaskInput(Description = "The stage to build in a multi-stage Dockerfile.")]
    public InputString Target { get; init; }

    /// <summary>For example <c>linux/amd64</c>.</summary>
    [TaskInput(Description = "The platform to build for, e.g. linux/amd64.")]
    public InputString Platform { get; init; }

    /// <summary><c>KEY=VALUE</c> items, one <c>--build-arg</c> each.</summary>
    [TaskInput(Description = "KEY=VALUE items, one --build-arg each.")]
    public IReadOnlyList<InputString>? BuildArgs { get; init; }

    /// <summary>
    /// Build secrets, one <c>--secret</c> each, which a Dockerfile reads with
    /// <c>RUN --mount=type=secret,id=&lt;id&gt;</c>. Unlike a build argument, a secret isn't kept in the
    /// image or its history. Each item is one of:
    /// <list type="bullet">
    /// <item><c>id=nuget,env=NUGET_TOKEN</c>: from an environment variable docker can see.</item>
    /// <item><c>id=npmrc,src=.npmrc</c>: from a file.</item>
    /// <item><c>id=nuget,value=$(nuget_token)</c>: from a workflow variable or parameter. The value
    /// reaches docker through an environment variable, never the command line. Everything after
    /// <c>value=</c> is the value, commas included, so put <c>value=</c> last.</item>
    /// </list>
    /// Needs BuildKit, which Docker uses by default.
    /// </summary>
    [TaskInput(Description = "Build secrets, one --secret each, read in the Dockerfile with RUN --mount=type=secret: id=nuget,env=NUGET_TOKEN, id=npmrc,src=.npmrc, or id=nuget,value=$(nuget_token), which reaches docker through an environment variable, never the command line. Unlike buildArgs, a secret isn't kept in the image.")]
    public IReadOnlyList<InputString>? Secrets { get; init; }

    /// <summary>Defaults to false.</summary>
    [TaskInput(Description = "Build without using cached layers. Defaults to false.")]
    public bool? NoCache { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>docker</c>, e.g. <c>DOCKER_BUILDKIT=1</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for docker, e.g. DOCKER_BUILDKIT=1.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    /// <summary>A secret given as <c>value=</c> reaches docker in an environment variable named this, then the id.</summary>
    internal const string SecretEnvironmentPrefix = "LOOM_SECRET_";

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var arguments = BuildArguments(context);
        var options = Options(context);
        WarnAboutSecretBuildArgs(context, options);

        var environment = new Dictionary<string, string>(
            options.GetEnvironment("environmentVariables", EnvironmentVariables) ?? new Dictionary<string, string>(),
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var secret in ParseSecrets(context, options))
        {
            if (secret.EnvironmentName is { } name)
            {
                environment[name] = secret.Value!;
            }
        }

        return ProcessRunner.RunCheckedAsync(
            context,
            "docker build",
            "docker",
            arguments,
            new ProcessRunOptions { EnvironmentVariables = environment.Count > 0 ? environment : null, StandardErrorIsProgress = true },
            cancellationToken);
    }

    private static TaskOptions Options(StepContext context) =>
        new(context, "dockerfile", "context", "tag", "target", "platform", "buildArgs", "secrets", "noCache", "environmentVariables");

    /// <summary>One <c>--secret</c>: its argument, and for a <c>value=</c> secret the environment variable that carries the value.</summary>
    internal sealed record BuildSecret(string Id, string Argument, string? EnvironmentName, string? Value);

    internal IReadOnlyList<BuildSecret> ParseSecrets(StepContext context, TaskOptions options)
    {
        const string valueField = ",value=";
        var secrets = new List<BuildSecret>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var environmentNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in options.GetList("secrets", Secrets))
        {
            // Everything after value= is the value, which may hold commas; only the part before it is
            // ever quoted in an error, so a value can't leak through a message.
            var valueAt = item.IndexOf(valueField, StringComparison.Ordinal);
            var spec = valueAt >= 0 ? item[..valueAt] : item;
            var value = valueAt >= 0 ? item[(valueAt + valueField.Length)..] : null;
            if (item.StartsWith("value=", StringComparison.Ordinal))
            {
                throw Error("starts with value=; give the id first, e.g. id=nuget,value=$(nuget_token).");
            }

            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in spec.Split(',', StringSplitOptions.TrimEntries))
            {
                var separator = field.IndexOf('=');
                if (separator <= 0)
                {
                    throw Error($"'{spec}' isn't a list of key=value fields, e.g. id=nuget,env=NUGET_TOKEN.");
                }

                fields[field[..separator]] = field[(separator + 1)..];
            }

            if (!fields.TryGetValue("id", out var id) || id.Length == 0)
            {
                throw Error($"'{spec}' has no id. Give each one, e.g. id=nuget,env=NUGET_TOKEN; the Dockerfile reads it with RUN --mount=type=secret,id=nuget.");
            }

            if (!ids.Add(id))
            {
                throw Error($"'{id}' is given more than once.");
            }

            if (value is null)
            {
                secrets.Add(new BuildSecret(id, spec, null, null));
                continue;
            }

            if (fields.Count > 1)
            {
                throw Error($"'{id}' has value= with other fields; value= takes only an id, e.g. id={id},value=$(variable).");
            }

            if (value.Length == 0)
            {
                throw Error($"'{id}' has an empty value.");
            }

            var environmentName = SecretEnvironmentPrefix + new string(id.Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToUpperInvariant(c) : '_').ToArray());
            if (!environmentNames.Add(environmentName))
            {
                throw Error($"'{id}' would share the environment variable {environmentName} with another secret; give them ids that differ in more than punctuation or case.");
            }

            secrets.Add(new BuildSecret(id, $"id={id},env={environmentName}", environmentName, value));
        }

        return secrets;

        LoomTaskException Error(string message) => new($"Step '{context.DisplayName}': secret {message}");
    }

    /// <summary>A build argument is kept in the image's history, where anyone with the image can read it.</summary>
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
                    "Build argument '{Name}' holds a secret, and build arguments are kept in the image's history. Pass it with 'secrets' instead (id=...,value=...) and read it with RUN --mount=type=secret.",
                    separator > 0 ? buildArg[..separator] : buildArg);
            }
        }
    }

    /// <summary>Separated from <see cref="ExecuteAsync"/> so it can be unit tested without the real docker CLI.</summary>
    internal List<string> BuildArguments(StepContext context)
    {
        var options = Options(context);

        var arguments = new List<string> { "build", "--file", options.Get("dockerfile", Dockerfile, "Dockerfile") };

        foreach (var tag in options.GetRequiredList("tag", Tags))
        {
            arguments.Add("--tag");
            arguments.Add(tag);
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

        if (options.GetBool("noCache", NoCache))
        {
            arguments.Add("--no-cache");
        }

        foreach (var buildArg in options.GetList("buildArgs", BuildArgs))
        {
            arguments.Add("--build-arg");
            arguments.Add(buildArg);
        }

        foreach (var secret in ParseSecrets(context, options))
        {
            arguments.Add("--secret");
            arguments.Add(secret.Argument);
        }

        arguments.Add(options.Get("context", Context, "."));
        return arguments;
    }
}
