using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>Deletes the files matching glob patterns. Matching nothing is fine.</summary>
[TaskDescription("Deletes the files matching glob patterns. Matching nothing is fine.")]
public sealed class DeleteFilesTask : ITask
{
    public string Name => "delete-files";

    /// <summary>The directory the patterns are relative to. Defaults to the working directory.</summary>
    [TaskInput(Description = "The directory the patterns are relative to. Defaults to the working directory.")]
    public InputString From { get; init; }

    /// <summary>Glob patterns; <c>!</c> excludes. Required, so nothing is deleted by default.</summary>
    [TaskInput(Required = true, Description = "Glob patterns for the files to delete; a pattern starting with ! excludes. There is no default, so nothing is deleted by accident.")]
    public IReadOnlyList<InputString>? Files { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "from", "files");
        var from = FilePaths.Resolve(context, options.Get("from", From, "."));
        var patterns = options.GetRequiredList("files", Files);

        if (patterns.All(pattern => pattern.TrimStart().StartsWith('!')))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': 'files' only excludes; name the files to delete.");
        }

        var files = Directory.Exists(from) ? FileGlob.Match(from, patterns) : [];
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            File.Delete(Path.Combine(from, file));
        }

        context.Workflow.Logger.LogInformation("Deleted {Count} file(s) from '{From}'", files.Count, from);
        return Task.CompletedTask;
    }
}
