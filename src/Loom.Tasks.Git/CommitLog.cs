using System.Text;
using Loom.Core;

namespace Loom.Tasks.Git;

/// <param name="Files">The files it changed, relative to the repository's root; empty for a merge, or if they weren't asked for.</param>
internal sealed record LoggedCommit(string Hash, string Message, IReadOnlyList<string> Files);

internal static class CommitLog
{
    // Mark the start of a commit and the end of its message; not something a message has in it.
    private const char CommitStart = '\u001e';
    private const char MessageEnd = '\u001f';

    /// <summary>The commits that <c>git log</c> finds for revisions such as <c>main..HEAD</c>, or <c>HEAD</c> and <c>^main</c>, newest first.</summary>
    public static async Task<IReadOnlyList<LoggedCommit>> ReadAsync(
        StepContext context, string repository, IReadOnlyList<string> revisions, bool withFiles, bool withMerges, CancellationToken cancellationToken)
    {
        // The -c settings undo any of the user's that would add to the output or leave something out of it.
        List<string> arguments = ["-c", "log.showSignature=false", "-c", "log.showRoot=true", "log", "-z", "--format=%x1e%h %B%x1f"];
        if (withFiles)
        {
            // Without rename detection, a file moved between projects counts for both.
            arguments.AddRange(["--name-only", "--no-renames", "--no-relative"]);
        }

        if (!withMerges)
        {
            arguments.Add("--no-merges");
        }

        var output = new StringBuilder();
        await ProcessRunner.RunCheckedAsync(
            context,
            $"git log {string.Join(' ', revisions)}",
            "git",
            [.. arguments, "--end-of-options", .. revisions],
            new ProcessRunOptions { CapturedOutput = output, LogStandardOutput = false, OutputEncoding = Encoding.UTF8 },
            cancellationToken,
            repository).ConfigureAwait(false);

        return output.ToString().Split(CommitStart).Skip(1).Select(Parse).ToList();
    }

    private static LoggedCommit Parse(string text)
    {
        var parts = text.Split(MessageEnd, 2);
        var header = parts[0].Split(' ', 2);
        return new LoggedCommit(
            header[0],
            header.Length > 1 ? header[1].Trim() : "",
            parts.Length > 1 ? parts[1].Split(['\0', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries) : []);
    }
}
