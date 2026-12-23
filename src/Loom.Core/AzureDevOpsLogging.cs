namespace Loom.Core;

/// <summary>
/// Emits Azure Pipelines <a href="https://learn.microsoft.com/azure/devops/pipelines/scripts/logging-commands">logging commands</a>
/// so a step failure or a skipped target shows up as a proper annotation in the pipeline UI,
/// not just a line of plain text in the log. A workflow uses it automatically when the well-known <c>TF_BUILD</c>
/// environment variable is set (every Azure Pipelines agent sets it), or when run with <c>--ci azure</c>.
/// See <see cref="CiSystem"/> for GitHub Actions.
/// </summary>
public static class AzureDevOpsLogging
{
    public static bool IsRunningInAzureDevOps => CiEnvironment.Detect() == CiSystem.AzurePipelines;

    public static void LogIssue(string type, string message) => ConsoleOutput.WriteLine($"##vso[task.logissue type={type}]{Escape(message)}");

    /// <summary>Escapes a command's data (after the <c>]</c>): it stays on one line, and the agent restores it.</summary>
    internal static string EscapeData(string value) => value
        .Replace("%", "%AZP25", StringComparison.Ordinal)
        .Replace("\r", "%0D", StringComparison.Ordinal)
        .Replace("\n", "%0A", StringComparison.Ordinal);

    /// <summary>Escapes a property's value (before the <c>]</c>), which also mustn't hold <c>;</c> or <c>]</c>.</summary>
    internal static string EscapeProperty(string value) => Escape(value);

    private static string Escape(string value) => value
        .Replace("%", "%AZP25", StringComparison.Ordinal)
        .Replace("\r", "%0D", StringComparison.Ordinal)
        .Replace("\n", "%0A", StringComparison.Ordinal)
        .Replace("]", "%5D", StringComparison.Ordinal)
        .Replace(";", "%3B", StringComparison.Ordinal);
}
