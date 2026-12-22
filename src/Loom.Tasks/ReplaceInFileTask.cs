using System.Text;
using System.Text.RegularExpressions;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Replaces text in the files matching glob patterns, e.g. stamping a version into a file. Each
/// file keeps its encoding (and byte order mark) and line endings. By default it fails when the
/// text isn't found in any file, so a typo in <see cref="Find"/> doesn't pass silently.
/// </summary>
public sealed class ReplaceInFileTask : ITask
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(5);

    public string Name => "replace-in-file";

    /// <summary>The directory the patterns are relative to. Defaults to the working directory.</summary>
    public InputString From { get; init; }

    /// <summary>Glob patterns for the files to change; <c>!</c> excludes. Required.</summary>
    [TaskInput(Required = true)]
    public IReadOnlyList<InputString>? Files { get; init; }

    /// <summary>The text to find, or a regular expression with <see cref="Regex"/>. Required.</summary>
    [TaskInput(Required = true)]
    public InputString Find { get; init; }

    /// <summary>The replacement; empty removes what was found. With <see cref="Regex"/>, <c>$1</c> and <c>${name}</c> refer to groups.</summary>
    public InputString Replace { get; init; }

    /// <summary>Treat <see cref="Find"/> as a .NET regular expression. Defaults to false (plain text, case-sensitive).</summary>
    public bool? Regex { get; init; }

    /// <summary>Fail when nothing was found in any file. Defaults to true.</summary>
    public bool? FailIfNotFound { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "from", "files", "find", "replace", "regex", "failIfNotFound");
        var from = FilePaths.Resolve(context, options.Get("from", From, "."));
        var patterns = options.GetRequiredList("files", Files);
        var find = options.GetRequired("find", Find);
        var replace = options.GetOptional("replace", Replace) ?? "";
        var regex = options.GetBool("regex", Regex) ? NewRegex(context, find) : null;

        var files = FileGlob.Match(from, patterns);
        var changed = 0;
        var replacements = 0;

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(from, file);

            string text;
            Encoding encoding;
            using (var reader = new StreamReader(path, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true))
            {
                text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                encoding = reader.CurrentEncoding;
            }

            int count;
            string updated;
            if (regex is not null)
            {
                try
                {
                    count = regex.Count(text);
                    updated = count == 0 ? text : regex.Replace(text, replace);
                }
                catch (RegexMatchTimeoutException)
                {
                    throw new LoomTaskException(
                        $"Step '{context.DisplayName}': 'find' took longer than {RegexTimeout.TotalSeconds:0}s on '{file}'; simplify the pattern.");
                }
            }
            else
            {
                count = CountOccurrences(text, find);
                updated = count == 0 ? text : text.Replace(find, replace, StringComparison.Ordinal);
            }

            if (count == 0)
            {
                continue;
            }

            // The encoding the reader detected, so a file that had a byte order mark keeps it and one that didn't stays without.
            await File.WriteAllTextAsync(path, updated, encoding, cancellationToken).ConfigureAwait(false);
            changed++;
            replacements += count;
            context.Workflow.Logger.LogInformation("Replaced {Count} occurrence(s) in '{File}'", count, file);
        }

        if (replacements == 0 && options.GetBool("failIfNotFound", FailIfNotFound, defaultValue: true))
        {
            var where = files.Count == 0 ? "no files match the patterns" : $"none of the {files.Count} matching file(s) contain it";
            throw new LoomTaskException($"Step '{context.DisplayName}': '{find}' wasn't found in '{from}': {where}.");
        }

        context.Workflow.Logger.LogInformation("Made {Replacements} replacement(s) in {Changed} of {Files} file(s)", replacements, changed, files.Count);
    }

    private static Regex NewRegex(StepContext context, string pattern)
    {
        try
        {
            return new Regex(pattern, RegexOptions.CultureInvariant, RegexTimeout);
        }
        catch (ArgumentException ex)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': 'find' isn't a valid regular expression: {ex.Message}", ex);
        }
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
