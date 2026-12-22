using System.Text.Json;
using System.Text.Json.Nodes;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Merges an environment-specific overlay file (e.g. <c>appsettings.staging.json</c>) on top of a
/// base config file (e.g. <c>appsettings.json</c>) and writes the merged result to <c>output</c>, so
/// the file on disk is what actually ships for that environment. Nested objects merge and keys match
/// ignoring case, as in ASP.NET Core's configuration. Unlike ASP.NET Core, an overlay array replaces
/// the base array as a whole rather than index by index, and <c>"A:B"</c> keys aren't treated as paths.
/// </summary>
[TaskDescription("Merges an environment's JSON overlay (e.g. appsettings.staging.json) onto a base JSON file and writes the result. Objects merge and keys match ignoring case; an overlay array replaces the base array.")]
public sealed class TransformConfigTask : ITask
{
    public string Name => "transform-config";

    /// <summary>The base JSON file. Required.</summary>
    [TaskInput(Required = true, Description = "The base JSON file.")]
    public InputString Source { get; init; }

    /// <summary>The JSON file merged on top. Required.</summary>
    [TaskInput(Required = true, Description = "The JSON file merged on top.")]
    public InputString Overlay { get; init; }

    /// <summary>The file to write; not the source, so switching environment never builds on stale values. Required.</summary>
    [TaskInput(Required = true, Description = "The file to write. It can't be the source, so switching environment never builds on stale values.")]
    public InputString Output { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "source", "overlay", "output");
        var workingDirectory = context.Workflow.WorkingDirectory;
        var sourcePath = Path.Combine(workingDirectory, options.GetRequired("source", Source));
        var overlayPath = Path.Combine(workingDirectory, options.GetRequired("overlay", Overlay));
        var outputPath = Path.Combine(workingDirectory, options.GetRequired("output", Output));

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

    /// <summary>Recursively merges <paramref name="overlay"/> onto <paramref name="target"/> in place; keys match ignoring case, overlay values win, nested objects merge, everything else is replaced.</summary>
    private static void Merge(JsonObject target, JsonObject overlay)
    {
        foreach (var (overlayKey, overlayValue) in overlay)
        {
            var matches = target
                .Select(property => property.Key)
                .Where(name => string.Equals(name, overlayKey, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count > 1)
            {
                throw new LoomTaskException($"Cannot merge '{overlayKey}': the keys {string.Join(", ", matches)} differ only by case.");
            }

            // The base file's spelling is kept.
            var key = matches.Count == 1 ? matches[0] : overlayKey;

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
