using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>Runs <c>dotnet nuget push</c> for each package.</summary>
[TaskDescription("Runs dotnet nuget push for each package.")]
public sealed class NuGetPushTask : ITask, IRunsPrograms
{
    public string Name => "nuget-push";

    /// <inheritdoc/>
    public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["dotnet"];

    /// <summary>
    /// Package files, absolute or relative to the working directory; each may use wildcards
    /// (e.g. <c>artifacts/*.nupkg</c>), and one matching nothing is an error. Required. The input is named <c>package</c>.
    /// </summary>
    [TaskInput(Name = "package", Required = true, Description = "The package files, relative to the working directory; each may use wildcards, e.g. artifacts/*.nupkg. One matching nothing is an error.")]
    public IReadOnlyList<InputString>? Packages { get; init; }

    /// <summary>The feed URL or a source name from <c>nuget.config</c>. Required, so nothing goes to nuget.org by accident.</summary>
    [TaskInput(Required = true, Description = "The feed URL or a source name from nuget.config. There is no default, so nothing goes to nuget.org by accident.")]
    public InputString Source { get; init; }

    /// <summary>Use a secret variable, e.g. <c>$(nuget_api_key)</c>, so it's redacted from logs.</summary>
    [TaskInput(Description = "The feed's API key; use a secret variable, e.g. $(nuget_api_key).")]
    public InputString ApiKey { get; init; }

    /// <summary>Treat a package version that's already on the feed as success. Defaults to false.</summary>
    [TaskInput(Description = "Treat a package version already on the feed as success. Defaults to false.")]
    public bool? SkipDuplicate { get; init; }

    /// <summary><c>KEY=VALUE</c> items to set for <c>dotnet</c>.</summary>
    [TaskInput(Description = "KEY=VALUE items to set as environment variables for dotnet.")]
    public IReadOnlyList<InputString>? EnvironmentVariables { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var environment = Options(context).GetEnvironment("environmentVariables", EnvironmentVariables);

        foreach (var arguments in BuildCommands(context))
        {
            await DotNetCli.RunAsync(context, "nuget push", arguments, environment, cancellationToken).ConfigureAwait(false);
        }
    }

    private static TaskOptions Options(StepContext context) =>
        new(context, "package", "source", "apiKey", "skipDuplicate", "environmentVariables");

    /// <summary>The arguments for each package. Separated from <see cref="ExecuteAsync"/> so it can be unit tested without pushing anything.</summary>
    internal List<List<string>> BuildCommands(StepContext context)
    {
        var options = Options(context);
        var packages = options.GetRequiredList("package", Packages).SelectMany(pattern =>
        {
            var files = FileGlob.Expand(context.Workflow.WorkingDirectory, pattern);
            return files.Count > 0
                ? files
                : throw new LoomTaskException($"Step '{context.DisplayName}': no package matches '{pattern}'.");
        }).ToList();
        var source = options.GetRequired("source", Source);
        var apiKey = options.GetOptional("apiKey", ApiKey);
        var skipDuplicate = options.GetBool("skipDuplicate", SkipDuplicate);

        return packages.Select(package =>
        {
            var arguments = new List<string> { "nuget", "push", package, "--source", source };
            DotNetCli.AddOption(arguments, "--api-key", apiKey);

            if (skipDuplicate)
            {
                arguments.Add("--skip-duplicate");
            }

            return arguments;
        }).ToList();
    }
}
