using System.Diagnostics;

namespace Loom.Tasks.Git.Tests;

/// <summary>Sets up a real local git repository (via the actual <c>git</c> executable, entirely offline) to test the git tasks against, without depending on network access to a real remote.</summary>
internal static class GitTestRepository
{
    public static void InitWithOneCommit(string path, string fileName = "file.txt", string content = "hello")
    {
        Directory.CreateDirectory(path);
        RunGit(path, "init", "-b", "main");
        ConfigureIdentity(path);
        File.WriteAllText(Path.Combine(path, fileName), content);
        RunGit(path, "add", ".");
        RunGit(path, "commit", "-m", "initial commit");
    }

    public static void CreateBranch(string path, string branchName, string fileName, string content)
    {
        RunGit(path, "checkout", "-b", branchName);
        File.WriteAllText(Path.Combine(path, fileName), content);
        RunGit(path, "add", ".");
        RunGit(path, "commit", "-m", $"commit on {branchName}");
        RunGit(path, "checkout", "main");
    }

    private static void ConfigureIdentity(string path)
    {
        RunGit(path, "config", "user.email", "loom-tests@example.com");
        RunGit(path, "config", "user.name", "Loom Tests");
    }

    public static void RunGit(string workingDirectory, params string[] arguments) => Output(workingDirectory, arguments);

    /// <summary>Runs git and returns its trimmed standard output.</summary>
    public static string Output(string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed in '{workingDirectory}': {stderr}");
        }

        return stdoutTask.Result.Trim();
    }
}
