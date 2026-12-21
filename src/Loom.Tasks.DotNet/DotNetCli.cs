using Loom.Core;

namespace Loom.Tasks.DotNet;

/// <summary>Runs a <c>dotnet</c> command for a step, failing the step if it exits non-zero.</summary>
internal static class DotNetCli
{
    public static Task RunAsync(
        StepContext context,
        string verb,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environmentVariables,
        CancellationToken cancellationToken) =>
        ProcessRunner.RunCheckedAsync(
            context,
            $"dotnet {verb}",
            "dotnet",
            arguments,
            new ProcessRunOptions { EnvironmentVariables = environmentVariables },
            cancellationToken);

    /// <summary>Adds <paramref name="flag"/> and <paramref name="value"/> when the value is set.</summary>
    public static void AddOption(List<string> arguments, string flag, string? value)
    {
        if (value is not null)
        {
            arguments.Add(flag);
            arguments.Add(value);
        }
    }
}
