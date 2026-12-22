using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>Copies files matching glob patterns into a directory, keeping their folders unless flattened.</summary>
[TaskDescription("Copies the files matching glob patterns into a directory, keeping their folders unless flattened.")]
public sealed class CopyFilesTask : ITask
{
    public string Name => "copy-files";

    /// <summary>The directory the patterns are relative to. Defaults to the working directory.</summary>
    [TaskInput(Description = "The directory the patterns are relative to. Defaults to the working directory.")]
    public InputString From { get; init; }

    /// <summary>Glob patterns; <c>!</c> excludes. Defaults to everything (<c>**/*</c>).</summary>
    [TaskInput(Description = "Glob patterns for the files to copy; a pattern starting with ! excludes. Defaults to everything (**/*).")]
    public IReadOnlyList<InputString>? Files { get; init; }

    /// <summary>The destination directory, created if needed. Required.</summary>
    [TaskInput(Required = true, Description = "The destination directory, created if needed.")]
    public InputString To { get; init; }

    /// <summary>Put every file directly in <see cref="To"/> instead of keeping its folders. Two files with the same name are then an error. Defaults to false.</summary>
    [TaskInput(Description = "Put every file directly in the destination instead of keeping its folders; two files with the same name are then an error. Defaults to false.")]
    public bool? Flatten { get; init; }

    /// <summary>Replace files that already exist. Defaults to true.</summary>
    [TaskInput(Description = "Replace files that already exist. Defaults to true.")]
    public bool? Overwrite { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "from", "files", "to", "flatten", "overwrite");
        var from = FilePaths.Resolve(context, options.Get("from", From, "."));
        var patterns = options.GetList("files", Files);
        var to = FilePaths.Resolve(context, options.GetRequired("to", To));
        var flatten = options.GetBool("flatten", Flatten);
        var overwrite = options.GetBool("overwrite", Overwrite, defaultValue: true);

        var files = FileGlob.Match(from, patterns)
            .Where(file => !FilePaths.IsSameOrInside(Path.Combine(from, file), to))   // don't copy earlier output into itself
            .ToList();
        if (files.Count == 0)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': no files in '{from}' match {string.Join(", ", patterns.DefaultIfEmpty("**/*"))}.");
        }

        var destinations = files.ToDictionary(file => file, file => Path.Combine(to, flatten ? Path.GetFileName(file) : file));
        var clash = destinations.GroupBy(pair => pair.Value, OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (clash is not null)
        {
            throw new LoomTaskException(
                $"Step '{context.DisplayName}': {string.Join(" and ", clash.Select(pair => pair.Key))} would both be copied to '{clash.Key}'.");
        }

        foreach (var (file, destination) in destinations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            try
            {
                File.Copy(Path.Combine(from, file), destination, overwrite);
            }
            catch (IOException ex) when (!overwrite && File.Exists(destination))
            {
                throw new LoomTaskException($"Step '{context.DisplayName}': '{destination}' already exists.", ex);
            }
        }

        context.Workflow.Logger.LogInformation("Copied {Count} file(s) from '{From}' to '{To}'", files.Count, from, to);
        return Task.CompletedTask;
    }
}
