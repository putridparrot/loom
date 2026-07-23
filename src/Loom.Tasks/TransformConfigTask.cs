using System.Text.Json;
using System.Text.Json.Nodes;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Merges an environment-specific overlay file (e.g. <c>appsettings.staging.json</c>) on top of a
/// base config file (e.g. <c>appsettings.json</c>) and writes the merged result, the same shape as
/// ASP.NET Core's own <c>appsettings.{Environment}.json</c> layering but applied ahead of time so the
/// output on disk is what actually ships for that environment.
/// </summary>
public sealed class TransformConfigTask : ITask
{
    public string Name => "transform-config";

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var workingDirectory = context.Workflow.WorkingDirectory;
        var sourcePath = Path.Combine(workingDirectory, context.GetRequiredInput("source"));
        var overlayPath = Path.Combine(workingDirectory, context.GetRequiredInput("overlay"));
        var outputPath = Path.Combine(workingDirectory, context.GetInput("output", context.GetRequiredInput("source")));

        if (!File.Exists(sourcePath))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': source file not found: '{sourcePath}'.");
        }

        if (!File.Exists(overlayPath))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': overlay file not found: '{overlayPath}'.");
        }

        var source = ParseJsonObject(sourcePath);
        var overlay = ParseJsonObject(overlayPath);

        Merge(source, overlay);

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var json = source.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(outputPath, json + Environment.NewLine);

        context.Workflow.Logger.LogInformation(
            "Merged '{Overlay}' onto '{Source}' -> '{Output}'",
            Path.GetFileName(overlayPath),
            Path.GetFileName(sourcePath),
            outputPath);

        return Task.CompletedTask;
    }

    private static JsonObject ParseJsonObject(string path)
    {
        var node = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        });

        return node as JsonObject
            ?? throw new LoomTaskException($"'{path}' does not contain a JSON object at its root.");
    }

    /// <summary>Recursively merges <paramref name="overlay"/> onto <paramref name="target"/> in place; overlay values win, nested objects merge, everything else is replaced.</summary>
    private static void Merge(JsonObject target, JsonObject overlay)
    {
        foreach (var (key, overlayValue) in overlay)
        {
            if (overlayValue is JsonObject overlayObject &&
                target[key] is JsonObject targetObject)
            {
                Merge(targetObject, overlayObject);
            }
            else
            {
                target[key] = overlayValue?.DeepClone();
            }
        }
    }
}
