using System.Security.Cryptography;

namespace Loom.Core;

/// <summary>
/// Adds what a <c>pre-commit</c> hook's targets change in the staged files to the commit. A file with
/// changes that weren't staged is never added, since those would go into the commit too.
/// </summary>
internal sealed class Restaging
{
    private readonly GitQuery _git;
    private readonly string _workingDirectory;
    private readonly HashSet<string> _staged;
    private readonly Dictionary<string, string?> _partlyStaged = new(StringComparer.Ordinal);

    private Restaging(GitQuery git, string workingDirectory, IEnumerable<string> staged)
    {
        _git = git;
        _workingDirectory = Path.GetFullPath(workingDirectory);
        _staged = staged.ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Notes how the staged files are before the targets run.</summary>
    public static async Task<Restaging> StartAsync(GitQuery git, string workingDirectory, IEnumerable<string> staged)
    {
        var restaging = new Restaging(git, workingDirectory, staged);
        foreach (var file in await restaging.NotStagedAsync().ConfigureAwait(false))
        {
            restaging._partlyStaged[file] = restaging.Hash(file);
        }

        return restaging;
    }

    /// <summary>Adds the files the targets changed, and returns them.</summary>
    /// <exception cref="LoomException">They changed one that was only partly staged; nothing is added.</exception>
    public async Task<IReadOnlyList<string>> FinishAsync(CancellationToken cancellationToken, IProcessRunner processes)
    {
        var mixed = _partlyStaged.Where(file => Hash(file.Key) != file.Value).Select(file => file.Key).ToList();
        if (mixed.Count > 0)
        {
            throw new LoomException(
                $"The hook's targets changed {string.Join(", ", mixed)}, which also has changes you haven't staged, so Loom can't add only theirs to the commit. "
                + "Stage or stash the rest, then commit again.");
        }

        var changed = (await NotStagedAsync().ConfigureAwait(false)).Where(file => !_partlyStaged.ContainsKey(file)).ToList();
        if (changed.Count == 0)
        {
            return changed;
        }

        await AddAsync(_git, changed).ConfigureAwait(false);

        // "git commit <file>" commits from an index of its own, and has the one to leave behind
        // ready in index.lock. Without this, that one would undo the change as soon as it's committed.
        if (_git.IndexFile is { } index
            && Path.GetFileName(index).StartsWith("next-index-", StringComparison.Ordinal)
            && Path.Combine(Path.GetDirectoryName(index)!, "index.lock") is var left
            && File.Exists(left))
        {
            await AddAsync(new GitQuery("Adding to the commit", _workingDirectory, processes, cancellationToken, left), changed).ConfigureAwait(false);
        }

        return changed;
    }

    private static async Task AddAsync(GitQuery git, IReadOnlyList<string> files)
    {
        // In parts, since Windows limits how long a command line can be.
        foreach (var part in files.Chunk(100))
        {
            var (exitCode, _, error) = await git.RunAsync(["--literal-pathspecs", "add", "--", .. part]).ConfigureAwait(false);
            if (exitCode != 0)
            {
                throw new LoomException($"Couldn't add what the hook's targets changed to the commit: {error}");
            }
        }
    }

    private async Task<List<string>> NotStagedAsync() =>
        (await _git.DiffAsync().ConfigureAwait(false)).Where(_staged.Contains).ToList();

    /// <summary>What a file holds, to tell whether it changes; null if it isn't there.</summary>
    private string? Hash(string file)
    {
        var path = Path.GetFullPath(file, _workingDirectory);
        try
        {
            // An editor may have it open for writing, which needn't stop anyone reading it.
            using var content = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexString(SHA256.HashData(content));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LoomException(
                $"Couldn't read {file}, which has changes you haven't staged, so Loom can't tell whether the hook's targets change it: {ex.Message} "
                + "Close any program that has it open, then commit again.");
        }
    }
}
