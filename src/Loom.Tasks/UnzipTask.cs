using System.Formats.Tar;
using System.IO.Compression;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Extracts a <c>.zip</c>, <c>.tar</c>, <c>.tar.gz</c> or <c>.tgz</c> archive into a directory,
/// which is created if needed. An entry whose path would land outside that directory is an error.
/// </summary>
[TaskDescription("Extracts a .zip, .tar, .tar.gz or .tgz archive into a directory, which is created if needed.")]
public sealed class UnzipTask : ITask
{
    public string Name => "unzip";

    /// <summary>The archive. Its extension decides the format. Required.</summary>
    [TaskInput(Required = true, Description = "The archive. Its extension decides the format.")]
    public InputString Archive { get; init; }

    /// <summary>The directory to extract into. Required.</summary>
    [TaskInput(Required = true, Description = "The directory to extract into.")]
    public InputString To { get; init; }

    /// <summary>Replace files that already exist. Defaults to true; false makes an existing file an error.</summary>
    [TaskInput(Description = "Replace files that already exist. Defaults to true; false makes an existing file an error.")]
    public bool? Overwrite { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "archive", "to", "overwrite");
        var archive = FilePaths.Resolve(context, options.GetRequired("archive", Archive));
        var to = FilePaths.Resolve(context, options.GetRequired("to", To));
        var overwrite = options.GetBool("overwrite", Overwrite, defaultValue: true);

        if (!File.Exists(archive))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': archive not found: '{archive}'.");
        }

        Directory.CreateDirectory(to);
        var name = Path.GetFileName(archive).ToLowerInvariant();

        try
        {
            if (name.EndsWith(".zip", StringComparison.Ordinal))
            {
                await ZipFile.ExtractToDirectoryAsync(archive, to, overwrite, cancellationToken).ConfigureAwait(false);
            }
            else if (name.EndsWith(".tar.gz", StringComparison.Ordinal) || name.EndsWith(".tgz", StringComparison.Ordinal))
            {
                await using var file = File.OpenRead(archive);
                await using var gzip = new GZipStream(file, CompressionMode.Decompress);
                await TarFile.ExtractToDirectoryAsync(gzip, to, overwrite, cancellationToken).ConfigureAwait(false);
            }
            else if (name.EndsWith(".tar", StringComparison.Ordinal))
            {
                await TarFile.ExtractToDirectoryAsync(archive, to, overwrite, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                throw new LoomTaskException($"Step '{context.DisplayName}': '{archive}' isn't a .zip, .tar, .tar.gz or .tgz file.");
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // Includes an entry that would escape the directory, and an existing file without overwrite.
            throw new LoomTaskException($"Step '{context.DisplayName}': couldn't extract '{archive}': {ex.Message}", ex);
        }

        context.Workflow.Logger.LogInformation("Extracted '{Archive}' into '{To}'", archive, to);
    }
}
