using Loom.Core;

namespace Loom.Tasks;

/// <summary>Path rules shared by the file tasks.</summary>
internal static class FilePaths
{
    private static readonly StringComparison Comparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>A path from an input, made absolute against the workflow's working directory.</summary>
    public static string Resolve(StepContext context, string path) =>
        Path.GetFullPath(Path.Combine(context.Workflow.WorkingDirectory, path));

    /// <summary>
    /// Fails for a directory whose removal would take the workflow with it: a drive or file system
    /// root, the working directory, or one of its parents.
    /// </summary>
    public static void RejectUnsafeToRemove(StepContext context, string directory)
    {
        var full = Trim(Path.GetFullPath(directory));
        var workingDirectory = Trim(Path.GetFullPath(context.Workflow.WorkingDirectory));

        if (string.Equals(full, Trim(Path.GetPathRoot(full) ?? ""), Comparison) || IsSameOrInside(workingDirectory, full))
        {
            throw new LoomTaskException(
                $"Step '{context.DisplayName}': refusing to remove '{directory}': it is a root, the working directory or one of its parents.");
        }
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="directory"/> or somewhere inside it.</summary>
    public static bool IsSameOrInside(string path, string directory)
    {
        path = Trim(Path.GetFullPath(path));
        directory = Trim(Path.GetFullPath(directory));
        return string.Equals(path, directory, Comparison)
            || path.StartsWith(directory + Path.DirectorySeparatorChar, Comparison);
    }

    private static string Trim(string path) =>
        path.Length > 1 ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : path;
}
