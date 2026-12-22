using System.IO.Compression;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>Creates a zip file from the files matching glob patterns, keeping their folders. An existing zip file is replaced.</summary>
[TaskDescription("Creates a zip file from the files matching glob patterns, keeping their folders. An existing zip file is replaced.")]
public sealed class ZipTask : ITask
{
    public string Name => "zip";

    /// <summary>The directory to zip; entries are named relative to it. Required.</summary>
    [TaskInput(Required = true, Description = "The directory to zip; entries are named relative to it.")]
    public InputString From { get; init; }

    /// <summary>Glob patterns; <c>!</c> excludes. Defaults to everything (<c>**/*</c>).</summary>
    [TaskInput(Description = "Glob patterns for the files to include; a pattern starting with ! excludes. Defaults to everything (**/*).")]
    public IReadOnlyList<InputString>? Files { get; init; }

    /// <summary>The zip file to write. Required.</summary>
    [TaskInput(Required = true, Description = "The zip file to write.")]
    public InputString Output { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "from", "files", "output");
        var from = FilePaths.Resolve(context, options.GetRequired("from", From));
        var patterns = options.GetList("files", Files);
        var output = FilePaths.Resolve(context, options.GetRequired("output", Output));

        var files = FileGlob.Match(from, patterns)
            .Where(file => !FilePaths.IsSameOrInside(Path.Combine(from, file), output))   // a zip inside the folder it zips
            .ToList();
        if (files.Count == 0)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': no files in '{from}' match {string.Join(", ", patterns.DefaultIfEmpty("**/*"))}.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);

        // Written beside the output and moved into place, so a failure never leaves a partial zip behind.
        var temporary = output + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            await using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (var file in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entry = archive.CreateEntry(file.Replace('\\', '/'), CompressionLevel.Optimal);
                    entry.LastWriteTime = File.GetLastWriteTime(Path.Combine(from, file));

                    await using var source = File.OpenRead(Path.Combine(from, file));
                    await using var target = entry.Open();
                    await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
                }
            }

            File.Move(temporary, output, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }

        context.Workflow.Logger.LogInformation("Zipped {Count} file(s) from '{From}' into '{Output}'", files.Count, from, output);
    }
}
