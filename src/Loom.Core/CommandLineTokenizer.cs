namespace Loom.Core;

/// <summary>
/// Splits a single command-line string (as a user would type it) into individual arguments,
/// so a task like <c>exec</c> can accept one readable <c>arguments</c> input instead of an
/// awkward numbered list. Double-quoted segments keep their spaces as part of one argument
/// (e.g. <c>--set "image.tag=1.2.3 rc1"</c>); anything else is split on whitespace.
/// </summary>
public static class CommandLineTokenizer
{
    public static IReadOnlyList<string> Split(string commandLine)
    {
        var arguments = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;
        var hasToken = false;

        foreach (var c in commandLine)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
                continue;
            }

            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    arguments.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }

                continue;
            }

            current.Append(c);
            hasToken = true;
        }

        if (hasToken)
        {
            arguments.Add(current.ToString());
        }

        return arguments;
    }
}
