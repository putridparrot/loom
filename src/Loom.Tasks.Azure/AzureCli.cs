using System.Text;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks.Azure;

/// <summary>Runs the Azure CLI for a step, keeping its output out of the log (it can hold a token) and its errors in the failure.</summary>
internal static class AzureCli
{
    public static async Task RunAsync(
        StepContext context,
        string description,
        IEnumerable<string> arguments,
        IReadOnlyDictionary<string, string>? environment,
        CancellationToken cancellationToken,
        StringBuilder? capturedOutput = null)
    {
        var errors = new StringBuilder();
        var exitCode = await ProcessRunner.RunAsync(
            context,
            "az",
            arguments,
            new ProcessRunOptions
            {
                CapturedOutput = capturedOutput,
                LogStandardOutput = false,
                CapturedError = errors,
                LogStandardError = false,
                EnvironmentVariables = environment,
            },
            cancellationToken).ConfigureAwait(false);

        var errorText = errors.ToString().Trim();
        if (exitCode != 0)
        {
            throw new LoomTaskException(
                $"Step '{context.DisplayName}': '{description}' exited with code {exitCode}"
                + (errorText.Length == 0 ? "." : $": {errorText}"));
        }

        if (errorText.Length > 0)
        {
            context.Workflow.Logger.LogDebug("{Description} said: {Errors}", description, errorText);
        }
    }
}
