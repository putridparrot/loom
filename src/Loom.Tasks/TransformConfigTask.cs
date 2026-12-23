using System.Text.Json;
using System.Text.Json.Nodes;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Merges one or more environment-specific overlay files (e.g. <c>appsettings.staging.json</c>, then
/// <c>appsettings.local.json</c>) on top of a base config file (e.g. <c>appsettings.json</c>), in
/// order, and writes the merged result to <c>output</c>, so the file on disk is what actually ships
/// for that environment. Nested objects merge and keys match ignoring case, as in ASP.NET Core's
/// configuration. Unlike ASP.NET Core, an overlay array replaces the base array as a whole rather
/// than index by index, and <c>"A:B"</c> keys are only treated as paths with <see cref="KeyPaths"/>.
/// </summary>
[TaskDescription("Merges JSON overlays (e.g. appsettings.staging.json), in order, onto a base JSON file and writes the result. Objects merge and keys match ignoring case; an overlay array replaces the base array.")]
public sealed class TransformConfigTask : ITask
{
    public string Name => "transform-config";

    /// <summary>The base JSON file. Required.</summary>
    [TaskInput(Required = true, Description = "The base JSON file.")]
    public InputString Source { get; init; }

    /// <summary>The JSON files merged on top, in order: a later one wins. Required. The input is named <c>overlay</c>.</summary>
    [TaskInput(Name = "overlay", Required = true, Description = "The JSON files merged on top, in order: a later one wins over an earlier one.")]
    public IReadOnlyList<InputString>? Overlays { get; init; }

    /// <summary>The file to write; not the source, so switching environment never builds on stale values. Required.</summary>
    [TaskInput(Required = true, Description = "The file to write. It can't be the source, so switching environment never builds on stale values.")]
    public InputString Output { get; init; }

    /// <summary>Skip an overlay file that isn't there instead of failing, e.g. a developer's own <c>appsettings.local.json</c>.</summary>
    [TaskInput(Description = "Skip an overlay file that isn't there, instead of failing. The log says which were skipped.")]
    public bool? OptionalOverlays { get; init; }

    /// <summary>
    /// Read a <c>:</c> in an overlay key as a path into nested objects, as ASP.NET Core does:
    /// <c>"Logging:LogLevel:Default"</c> sets <c>Default</c> in <c>LogLevel</c> in <c>Logging</c>.
    /// Off by default, since keys such as URLs can contain a colon.
    /// </summary>
    [TaskInput(Description = "Read a ':' in an overlay key as a path into nested objects, as ASP.NET Core does: \"Logging:LogLevel:Default\" sets Default in LogLevel in Logging.")]
    public bool? KeyPaths { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "source", "overlay", "output", "optionalOverlays", "keyPaths");
        var workingDirectory = context.Workflow.WorkingDirectory;
        var sourcePath = Path.Combine(workingDirectory, options.GetRequired("source", Source));
        var overlayPaths = options.GetRequiredList("overlay", Overlays)
            .Select(overlay => Path.Combine(workingDirectory, overlay))
            .ToList();
        var outputPath = Path.Combine(workingDirectory, options.GetRequired("output", Output));
        var optionalOverlays = options.GetBool("optionalOverlays", OptionalOverlays);
        var keyPaths = options.GetBool("keyPaths", KeyPaths);

        if (!File.Exists(sourcePath))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': source file not found: '{sourcePath}'.");
        }

        var source = ParseJsonObject(sourcePath);
        var merged = new List<string>();
        foreach (var overlayPath in overlayPaths)
        {
            if (!File.Exists(overlayPath))
            {
                if (!optionalOverlays)
                {
                    throw new LoomTaskException($"Step '{context.DisplayName}': overlay file not found: '{overlayPath}'.");
                }

                context.Workflow.Logger.LogInformation("Skipped '{Overlay}': it isn't there.", overlayPath);
                continue;
            }

            Merge(source, ParseJsonObject(overlayPath), keyPaths, Path.GetFileName(overlayPath));
            merged.Add(Path.GetFileName(overlayPath));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        var json = source.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(outputPath, json + Environment.NewLine);

        if (merged.Count == 0)
        {
            context.Workflow.Logger.LogInformation(
                "No overlay was there: copied '{Source}' -> '{Output}'",
                Path.GetFileName(sourcePath),
                outputPath);
        }
        else
        {
            context.Workflow.Logger.LogInformation(
                "Merged {Overlays} onto '{Source}' -> '{Output}'",
                string.Join(", then ", merged.Select(name => $"'{name}'")),
                Path.GetFileName(sourcePath),
                outputPath);
        }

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

    /// <summary>
    /// Recursively merges <paramref name="overlay"/> onto <paramref name="target"/> in place; keys match
    /// ignoring case, overlay values win, nested objects merge, everything else is replaced. With
    /// <paramref name="keyPaths"/>, an overlay key <c>"A:B"</c> is <c>B</c> inside <c>A</c>.
    /// </summary>
    private static void Merge(JsonObject target, JsonObject overlay, bool keyPaths, string overlayName)
    {
        foreach (var (overlayKey, overlayValue) in overlay)
        {
            var path = keyPaths ? overlayKey.Split(':') : [overlayKey];
            if (path.Any(string.IsNullOrEmpty))
            {
                throw new LoomTaskException($"Cannot merge '{overlayKey}' from '{overlayName}': a key path can't have an empty part.");
            }

            // Walk (and make, where missing) the objects the path goes through.
            var parent = target;
            for (var i = 0; i < path.Length - 1; i++)
            {
                var step = FindKey(parent, path[i], overlayKey, overlayName);
                switch (parent[step])
                {
                    case JsonObject child:
                        parent = child;
                        break;
                    case null:
                        var created = new JsonObject();
                        parent[step] = created;
                        parent = created;
                        break;
                    default:
                        var what = parent[step] is JsonArray ? "an array, which an overlay replaces as a whole" : "a value, not an object";
                        throw new LoomTaskException(
                            $"Cannot merge '{overlayKey}' from '{overlayName}': '{string.Join(':', path[..(i + 1)])}' is {what}.");
                }
            }

            var key = FindKey(parent, path[^1], overlayKey, overlayName);
            if (overlayValue is JsonObject overlayObject &&
                parent[key] is JsonObject targetObject)
            {
                Merge(targetObject, overlayObject, keyPaths, overlayName);
            }
            else if (overlayValue is JsonObject newObject && keyPaths)
            {
                // Copied through Merge so its own "A:B" keys become paths too.
                var copy = new JsonObject();
                Merge(copy, newObject, keyPaths, overlayName);
                parent[key] = copy;
            }
            else
            {
                parent[key] = overlayValue?.DeepClone();
            }
        }
    }

    /// <summary>The key in <paramref name="target"/> matching <paramref name="name"/> ignoring case (the base file's spelling is kept), or <paramref name="name"/> when there's none.</summary>
    private static string FindKey(JsonObject target, string name, string overlayKey, string overlayName)
    {
        var matches = target
            .Select(property => property.Key)
            .Where(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count > 1)
        {
            throw new LoomTaskException(
                $"Cannot merge '{overlayKey}' from '{overlayName}': the keys {string.Join(", ", matches)} differ only by case.");
        }

        return matches.Count == 1 ? matches[0] : name;
    }
}
