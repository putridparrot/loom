using System.Text;

namespace Loom.Core;

/// <summary>
/// Finds and launches <c>.cmd</c>/<c>.bat</c> tools on Windows. cmd.exe parses its command line
/// differently from ordinary programs, so arguments need their own quoting: the usual
/// <c>ArgumentList</c> escaping would let an argument such as <c>a&amp;b</c> run a second command.
/// </summary>
internal static class WindowsBatchCommand
{
    public static string Shell => Path.Combine(Environment.SystemDirectory, "cmd.exe");

    /// <summary>Looks on PATH for a batch file called <paramref name="name"/>; null if there isn't one, or this isn't a bare command name on Windows.</summary>
    public static string? Find(string name)
    {
        if (!OperatingSystem.IsWindows() || name.Length == 0 || name.IndexOfAny(['\\', '/', ':']) >= 0)
        {
            return null;
        }

        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var directory = entry.Trim('"');
            if (!Path.IsPathFullyQualified(directory))
            {
                continue;
            }

            foreach (var extension in new[] { ".cmd", ".bat" })
            {
                var candidate = Path.Combine(directory, name + extension);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>Builds cmd.exe's own arguments. <c>/v:off</c> disables <c>!var!</c> expansion; <c>/s</c> strips exactly the outer pair of quotes.</summary>
    public static string BuildShellArguments(string batchPath, IEnumerable<string> arguments)
    {
        var command = new StringBuilder("/d /v:off /s /c \"").Append(Quote(batchPath, force: true));
        foreach (var argument in arguments)
        {
            command.Append(' ').Append(Quote(argument, force: false));
        }

        return command.Append('"').ToString();
    }

    private static string Quote(string value, bool force)
    {
        // These can't be passed through cmd.exe literally in every batch file, even when quoted.
        if (value.IndexOfAny(['"', '%', '\r', '\n', '\0']) >= 0)
        {
            throw new LoomTaskException("An argument to a Windows batch file contains a double quote, percent sign, or line break, which cannot be passed safely.");
        }

        if (!force && value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || "_-./:\\@+~".Contains(c)))
        {
            return value;
        }

        // A trailing backslash would otherwise escape the closing quote in the program the batch file calls.
        var trailingBackslashes = value.Length - value.TrimEnd('\\').Length;
        return $"\"{value}{new string('\\', trailingBackslashes)}\"";
    }
}
