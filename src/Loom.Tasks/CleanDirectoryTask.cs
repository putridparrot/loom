using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Empties directories (creating any that don't exist), e.g. an output folder before a build.
/// A root, the working directory or one of its parents is refused.
/// </summary>
[TaskDescription("Empties directories, creating any that don't exist, e.g. an output folder before a build. A root, the working directory or one of its parents is refused.")]
public sealed class CleanDirectoryTask : ITask
{
    public string Name => "clean-directory";

    /// <summary>The directories to empty, relative to the working directory. Required. The input is named <c>directory</c>.</summary>
    [TaskInput(Name = "directory", Required = true, Description = "The directories to empty, relative to the working directory.")]
    public IReadOnlyList<InputString>? Directories { get; init; }

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "directory");
        var directories = options.GetRequiredList("directory", Directories).Select(path => FilePaths.Resolve(context, path)).ToList();

        // Check them all first, so a bad entry doesn't leave the others half done.
        foreach (var directory in directories)
        {
            FilePaths.RejectUnsafeToRemove(context, directory);
        }

        foreach (var directory in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (Directory.Exists(directory))
            {
                var info = new DirectoryInfo(directory);
                foreach (var file in info.EnumerateFiles())
                {
                    file.Attributes = FileAttributes.Normal;   // read-only files (e.g. from git) can't be deleted otherwise
                    file.Delete();
                }

                foreach (var subdirectory in info.EnumerateDirectories())
                {
                    DeleteTree(subdirectory);
                }
            }
            else
            {
                Directory.CreateDirectory(directory);
            }

            context.Workflow.Logger.LogInformation("Cleaned '{Directory}'", directory);
        }

        return Task.CompletedTask;
    }

    private static void DeleteTree(DirectoryInfo directory)
    {
        // A link to a directory is removed itself; what it points at is left alone.
        if (directory.LinkTarget is not null)
        {
            directory.Delete();
            return;
        }

        foreach (var file in directory.EnumerateFiles())
        {
            file.Attributes = FileAttributes.Normal;
            file.Delete();
        }

        foreach (var subdirectory in directory.EnumerateDirectories())
        {
            DeleteTree(subdirectory);
        }

        directory.Delete();
    }
}
