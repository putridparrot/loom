namespace Loom.Core;

/// <summary><c>$(hook.files)</c> and <c>$(hook.message_file)</c>: what a git hook gives the steps it runs.</summary>
internal static class HookFileList
{
    public const string Files = "hook.files";
    public const string MessageFile = "hook.message_file";

    /// <summary>
    /// One item of a list input, expanded. An item that is just <c>$(hook.files)</c> becomes one for each
    /// file, so a path with a space stays whole.
    /// </summary>
    public static IEnumerable<string> ExpandItem(string item, IReadOnlyList<string>? files, IReadOnlyDictionary<string, string> variables) =>
        files is not null && item.Trim().Equals($"$({Files})", StringComparison.OrdinalIgnoreCase)
            ? files
            : [VariableExpander.Expand(item, variables)];

    public static bool IsUsedIn(string text) => VariableExpander.References(text).Contains(Files, StringComparer.OrdinalIgnoreCase);

    public static bool IsUsedBy(StepDefinition step) => PlanCheck.References(step).Contains(Files, StringComparer.OrdinalIgnoreCase);

    /// <summary>What to add to the error for a variable that isn't there, if it's one of these.</summary>
    public static string Hint(string variable) =>
        variable.Equals(Files, StringComparison.OrdinalIgnoreCase)
            ? " Loom sets it in a git hook that's about files, for an item of a list that is nothing else. For other runs, give it a value of your own, such as \".\"."
            : variable.Equals(MessageFile, StringComparison.OrdinalIgnoreCase)
                ? $" Loom sets it in the {string.Join(", ", GitHooks.WithMessageFile)} hooks."
                : "";

    /// <summary>
    /// The files for one step: those still there, relative to the folder it runs in, since that's what
    /// the program it starts will take them to be relative to.
    /// </summary>
    public static IReadOnlyList<string> For(StepDefinition step, IReadOnlyList<string> files, string workingDirectory, IReadOnlyDictionary<string, string> variables)
    {
        const string input = "workingDirectory";
        var folder = step.Inputs.TryGetValue(input, out var given) ? given
            : TaskInputs.DescribeWithProperties(step.Task).FirstOrDefault(option => option.Descriptor.Name == input).Property?.GetValue(step.Task) is InputString { IsSet: true } property ? property.Template
            : null;
        var root = Path.GetFullPath(workingDirectory);
        var from = string.IsNullOrWhiteSpace(folder) ? root : Path.GetFullPath(VariableExpander.Expand(folder, variables), root);

        return files.Select(file => Path.GetFullPath(file, root))
            .Where(File.Exists)
            .Select(file => ChangedFiles.RelativePath(from, file))
            // A program would take a name like this for an option.
            .Select(file => file.StartsWith('-') ? "./" + file : file)
            .ToList();
    }
}
