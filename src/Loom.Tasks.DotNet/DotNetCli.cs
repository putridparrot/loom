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
            new ProcessRunOptions { EnvironmentVariables = WithDefaults(environmentVariables) },
            cancellationToken);

    /// <summary>
    /// The step's environment variables, plus <c>DOTNET_NOLOGO=1</c> so the welcome banner doesn't
    /// start every step's output. A value the step or the environment already sets wins.
    /// </summary>
    public static IReadOnlyDictionary<string, string> WithDefaults(IReadOnlyDictionary<string, string>? environmentVariables)
    {
        var result = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (Environment.GetEnvironmentVariable("DOTNET_NOLOGO") is null)
        {
            result["DOTNET_NOLOGO"] = "1";
        }

        foreach (var (key, value) in environmentVariables ?? new Dictionary<string, string>())
        {
            result[key] = value;
        }

        return result;
    }

    /// <summary>Adds <paramref name="flag"/> once before each of <paramref name="values"/>.</summary>
    public static void AddEach(List<string> arguments, string flag, IEnumerable<string> values)
    {
        foreach (var value in values)
        {
            arguments.Add(flag);
            arguments.Add(value);
        }
    }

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
