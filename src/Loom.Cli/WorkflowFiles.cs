using Loom.Core;

namespace Loom.Cli;

/// <summary>The workflow files in the current directory, for a command that isn't given one.</summary>
internal static class WorkflowFiles
{
    public static List<string> Here() =>
        Directory.GetFiles(".", "*.loom.cs").Concat(Directory.GetFiles(".", "*.loom.json")).Select(file => Path.GetFileName(file)!).Order().ToList();

    /// <summary>The only one; an error if there are none, or several.</summary>
    public static string Only()
    {
        var files = Here();
        return files.Count switch
        {
            1 => files[0],
            0 => throw new LoomException("There's no *.loom.cs or *.loom.json file here; name the workflow file."),
            _ => throw new LoomException($"There's more than one workflow here; name one: {string.Join(", ", files)}."),
        };
    }
}
