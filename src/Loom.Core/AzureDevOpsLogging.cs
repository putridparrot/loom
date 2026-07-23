namespace Loom.Core;

/// <summary>
/// Emits Azure Pipelines <a href="https://learn.microsoft.com/azure/devops/pipelines/scripts/logging-commands">logging commands</a>
/// so a step failure or a skipped target shows up as a proper annotation in the pipeline UI,
/// not just a line of plain text in the log. Active automatically when the well-known <c>TF_BUILD</c>
/// environment variable is set (every Azure Pipelines agent sets it), or forced with <c>--ado</c>/<c>--no-ado</c>.
/// </summary>
public static class AzureDevOpsLogging
{
    public static bool IsRunningInAzureDevOps => Environment.GetEnvironmentVariable("TF_BUILD") == "True";

    public static void LogIssue(string type, string message) => Console.WriteLine($"##vso[task.logissue type={type}]{Escape(message)}");

    private static string Escape(string value) => value
        .Replace("%", "%AZP25%", StringComparison.Ordinal)
        .Replace("\r", "%0D", StringComparison.Ordinal)
        .Replace("\n", "%0A", StringComparison.Ordinal)
        .Replace("]", "%5D", StringComparison.Ordinal)
        .Replace(";", "%3B", StringComparison.Ordinal);
}
