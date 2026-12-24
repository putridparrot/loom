using System.Text;

namespace Loom.Core;

/// <summary>The files a run with <c>--affected-since</c> or <c>--affected-files</c>, or a git hook, takes as changed.</summary>
/// <param name="Files">Paths relative to the working directory, with forward slashes; one outside it starts with <c>../</c>.</param>
/// <param name="Source">Where they came from, to follow "N changed file(s)", e.g. <c>since origin/main (1a2b3c4)</c>.</param>
internal sealed record ChangedFiles(IReadOnlyList<string> Files, string Source)
{
    /// <summary>The files a pattern can match: those in the working directory.</summary>
    public IReadOnlyList<string> InWorkingDirectory { get; } = Files.Where(file => !file.StartsWith("../", StringComparison.Ordinal)).ToList();

    /// <summary>Takes a list of paths, each absolute or relative to <paramref name="workingDirectory"/>.</summary>
    public static ChangedFiles FromList(IEnumerable<string> files, string workingDirectory) =>
        new(Normalize(files, workingDirectory), "given with --affected-files");

    /// <summary>Takes paths that are already as <see cref="Files"/> has them, in any order.</summary>
    public static ChangedFiles Of(IEnumerable<string> files, string source) => new(Tidy(files), source);

    /// <summary>
    /// Asks git what changed between the merge base of <paramref name="reference"/> and HEAD, and,
    /// with <paramref name="uncommitted"/>, what the working tree changes on top of that, untracked
    /// files included. A rename counts as both paths, and a deleted file counts.
    /// </summary>
    /// <exception cref="LoomException">The ref or its merge base isn't there, or git can't run.</exception>
    public static async Task<ChangedFiles> SinceAsync(
        string reference, bool uncommitted, string workingDirectory, IProcessRunner processes, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reference) || reference.StartsWith('-'))
        {
            throw new LoomException($"--affected-since expects a branch, tag or commit, got '{reference}'.");
        }

        var git = new GitQuery("--affected-since", workingDirectory, processes, cancellationToken);
        var (exitCode, output, error) = await git.RunAsync("rev-parse", "--is-shallow-repository").ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new LoomException($"--affected-since needs a git repository, and git can't read one in '{workingDirectory}': {error}");
        }

        var shallow = output == "true";

        if (!await git.HasCommitAsync(reference).ConfigureAwait(false))
        {
            throw new LoomException(
                $"--affected-since: git doesn't know '{reference}'. Check the name, or fetch it first: "
                + "a CI checkout often has only the branch being built (in GitHub Actions, use actions/checkout with fetch-depth: 0).");
        }

        (exitCode, var mergeBase, error) = await git.RunAsync("merge-base", reference, "HEAD").ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new LoomException(shallow
                ? $"--affected-since: this is a shallow clone without the commit where HEAD and '{reference}' split. "
                    + "Fetch the full history (in GitHub Actions, actions/checkout with fetch-depth: 0; in Azure Pipelines, fetchDepth: 0)."
                : $"--affected-since: HEAD and '{reference}' have no commit in common{(error.Length == 0 ? "" : $" ({error})")}.");
        }

        // Without a second commit, the diff is against the working tree, so it covers staged and unstaged changes too.
        var files = await (uncommitted ? git.DiffAsync(mergeBase) : git.DiffAsync(mergeBase, "HEAD")).ConfigureAwait(false);
        if (uncommitted)
        {
            files.AddRange(await git.ListAsync("ls-files", "--others", "--exclude-standard", "--full-name", "--", ":/").ConfigureAwait(false));
        }

        var commit = mergeBase.Length > 7 ? mergeBase[..7] : mergeBase;
        return Of(files, $"since {reference} ({commit}{(uncommitted ? ", and uncommitted" : "")})");
    }

    /// <summary>Reads an <c>--affected-files</c> list from a file, or from standard input for <c>-</c>.</summary>
    public static IReadOnlyList<string> ReadList(string path)
    {
        try
        {
            using var stream = path == "-" ? Console.OpenStandardInput() : File.OpenRead(path);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return ParseList(reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new LoomException($"Can't read the --affected-files list '{path}': {ex.Message}");
        }
    }

    /// <summary>One path per line, quoted or not as git writes them, or separated by NUL characters as with git's <c>-z</c>.</summary>
    internal static List<string> ParseList(string text) =>
        text.Contains('\0')
            ? [.. text.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(path => path.Trim().Length > 0)]
            : [.. text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Trim().Length > 0).Select(Unquote)];

    // Git puts a path with unusual characters in double quotes, with C-style escapes; \nnn is a byte of its UTF-8.
    private static string Unquote(string path)
    {
        if (path.Length < 2 || path[0] != '"' || path[^1] != '"')
        {
            return path;
        }

        var bytes = new List<byte>();
        var inner = path[1..^1];
        for (var i = 0; i < inner.Length; i++)
        {
            if (inner[i] != '\\' || i + 1 >= inner.Length)
            {
                var length = char.IsSurrogatePair(inner, i) ? 2 : 1;
                bytes.AddRange(Encoding.UTF8.GetBytes(inner.Substring(i, length)));
                i += length - 1;
                continue;
            }

            var escape = inner[++i];
            if (escape is >= '0' and <= '3' && i + 2 < inner.Length && inner[i + 1] is >= '0' and <= '7' && inner[i + 2] is >= '0' and <= '7')
            {
                bytes.Add((byte)(((escape - '0') * 64) + ((inner[i + 1] - '0') * 8) + (inner[i + 2] - '0')));
                i += 2;
                continue;
            }

            bytes.Add((byte)(escape switch
            {
                'a' => '\a',
                'b' => '\b',
                'f' => '\f',
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                'v' => '\v',
                _ => escape,
            }));
        }

        return Encoding.UTF8.GetString([.. bytes]);
    }

    private static List<string> Normalize(IEnumerable<string> files, string workingDirectory) =>
        Tidy(files.Select(file => RelativePath(workingDirectory, Path.GetFullPath(file, Path.GetFullPath(workingDirectory)))));

    /// <summary><paramref name="fullPath"/> as <see cref="Files"/> would have it.</summary>
    internal static string RelativePath(string workingDirectory, string fullPath) =>
        Path.GetRelativePath(workingDirectory, fullPath).Replace('\\', '/');

    // Loom's own state in .loom/ changes on every run, so it never counts.
    private static List<string> Tidy(IEnumerable<string> files) => files
        .Where(file => !file.StartsWith(IncrementalState.DirectoryName + "/", StringComparison.Ordinal))
        .Distinct(StringComparer.Ordinal)
        .Order(StringComparer.Ordinal)
        .ToList();
}
