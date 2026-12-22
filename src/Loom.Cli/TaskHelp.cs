using Loom.Core;

namespace Loom.Cli;

/// <summary>The text of <c>loom tasks</c> and <c>loom tasks &lt;name&gt;</c>, from the tasks' descriptions.</summary>
internal static class TaskHelp
{
    /// <summary>Every task, one per line, with its description; plugin tasks are marked.</summary>
    public static string List(IEnumerable<ITask> tasks, ISet<string> builtInNames)
    {
        var rows = tasks
            .OrderBy(task => task.Name, StringComparer.OrdinalIgnoreCase)
            .Select(task => (Name: builtInNames.Contains(task.Name) ? task.Name : $"{task.Name} (plugin)", Description: TaskInputs.DescriptionOf(task) ?? ""))
            .ToList();
        var width = rows.Max(row => row.Name.Length);

        var lines = new List<string> { "Available tasks:" };
        lines.AddRange(rows.Select(row => $"  {row.Name.PadRight(width)}  {row.Description}".TrimEnd()));
        lines.Add("");
        lines.Add("Run 'loom tasks <task>' to see a task's inputs.");
        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    /// <summary>One task: its description, then each input with its kind, whether it's required, and its description.</summary>
    public static string Describe(ITask task)
    {
        var lines = new List<string> { task.Name };
        if (TaskInputs.DescriptionOf(task) is { } description)
        {
            lines.Add("");
            lines.Add($"  {description}");
        }

        var inputs = TaskInputs.Describe(task);
        lines.Add("");
        if (inputs.Count == 0)
        {
            lines.Add("This task doesn't describe its inputs; see its documentation.");
        }
        else
        {
            lines.Add("Inputs:");
            var names = inputs.Select(input => input.Name).ToList();
            var kinds = inputs.Select(input => KindText(input.Kind) + (input.Required ? ", required" : "")).ToList();
            var nameWidth = names.Max(name => name.Length);
            var kindWidth = kinds.Max(kind => kind.Length);
            for (var i = 0; i < inputs.Count; i++)
            {
                lines.Add($"  {names[i].PadRight(nameWidth)}  {kinds[i].PadRight(kindWidth)}  {inputs[i].Description}".TrimEnd());
            }
        }

        return string.Join(Environment.NewLine, lines) + Environment.NewLine;
    }

    private static string KindText(TaskInputKind kind) => kind switch
    {
        TaskInputKind.Text => "text",
        TaskInputKind.Flag => "true/false",
        TaskInputKind.Number => "number",
        TaskInputKind.List => "list",
        TaskInputKind.NumberList => "number list",
        _ => kind.ToString(),
    };
}
