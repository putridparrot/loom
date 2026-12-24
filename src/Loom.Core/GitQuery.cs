using System.Text;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Core;

/// <summary>Asks git about the repository a working directory is in, without logging anything.</summary>
/// <param name="owner">What's asking, to start an error with, e.g. <c>--affected-since</c>.</param>
/// <param name="indexFile">The index to read instead of the repository's own: the one a commit being made uses.</param>
internal sealed class GitQuery(string owner, string workingDirectory, IProcessRunner processes, CancellationToken cancellationToken, string? indexFile = null)
{
    public string? IndexFile => indexFile;

    public async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] arguments)
    {
        var standardOutput = new StringBuilder();
        var standardError = new StringBuilder();

        // Quoted paths are plain ASCII, so they read the same whatever the console's encoding.
        var code = await processes.RunAsync(
            new ProcessRequest(
                "git",
                ["-c", "core.quotePath=true", .. arguments],
                workingDirectory,
                new ProcessRunOptions
                {
                    CapturedOutput = standardOutput,
                    CapturedError = standardError,
                    LogStandardOutput = false,
                    LogStandardError = false,
                    EnvironmentVariables = indexFile is null ? null : new Dictionary<string, string> { ["GIT_INDEX_FILE"] = indexFile },
                }),
            NullLogger.Instance,
            cancellationToken).ConfigureAwait(false);
        return (code, standardOutput.ToString().Trim(), standardError.ToString().Trim());
    }

    /// <summary>Runs a git command that lists paths from the repository's root, and returns them relative to the working directory.</summary>
    public async Task<List<string>> ListAsync(params string[] arguments)
    {
        var (code, text, error) = await RunAsync(arguments).ConfigureAwait(false);
        if (code != 0)
        {
            throw new LoomException($"{owner}: 'git {arguments[0]}' failed with exit code {code}: {error}");
        }

        var prefix = await PrefixAsync().ConfigureAwait(false);
        return ChangedFiles.ParseList(text).Select(file => FromRoot(file, prefix)).ToList();
    }

    /// <summary>
    /// The files that differ. <c>--no-renames</c> lists a rename as the old path and the new one.
    /// </summary>
    public Task<List<string>> DiffAsync(params string[] what) =>
        ListAsync(["diff", "--name-only", "--no-renames", "--no-relative", .. what, "--"]);

    public async Task<bool> HasCommitAsync(string reference) =>
        (await RunAsync("rev-parse", "--verify", "--quiet", reference + "^{commit}").ConfigureAwait(false)).ExitCode == 0;

    // Where the working directory is in the repository, e.g. "src/app/".
    private async Task<string> PrefixAsync()
    {
        var (_, prefix, _) = await RunAsync("rev-parse", "--show-prefix").ConfigureAwait(false);
        if (prefix.All(char.IsAscii))
        {
            return prefix;
        }

        // Unlike the lists, git doesn't quote this, so the console's encoding may have garbled it.
        var depth = prefix.Count(c => c == '/');
        return string.Join('/', Path.GetFullPath(workingDirectory).Replace('\\', '/').TrimEnd('/').Split('/')[^depth..]) + "/";
    }

    // Worked out from the text alone, so it's right even where the working directory's path goes through a link.
    private static string FromRoot(string file, string prefix)
    {
        var folders = prefix.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var parts = file.Split('/');
        var common = 0;
        while (common < folders.Length && common < parts.Length - 1 && folders[common] == parts[common])
        {
            common++;
        }

        return string.Join('/', Enumerable.Repeat("..", folders.Length - common).Concat(parts.Skip(common)));
    }
}
