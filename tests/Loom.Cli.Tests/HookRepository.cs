using System.Diagnostics;
using System.Text;

namespace Loom.Cli.Tests;

/// <summary>A real repository, with git running the scripts <c>loom hooks install</c> writes.</summary>
public abstract class HookRepository : IDisposable
{
    protected readonly string _root = Directory.CreateTempSubdirectory("loom hooks'").FullName;
    protected readonly string _repository;
    private readonly string _bin;
    protected readonly Dictionary<string, string?> _environment;

    protected HookRepository()
    {
        _repository = Path.Combine(_root, "repository");
        _bin = Path.Combine(_root, "bin");
        Write(_bin, "loom", $"#!/bin/sh\nexec dotnet \"{Path.Combine(AppContext.BaseDirectory, "loom.dll").Replace('\\', '/')}\" \"$@\"\n", executable: true);
        Write(_root, "gitconfig", "[user]\n\tname = Loom Tests\n\temail = loom-tests@example.com\n[init]\n\tdefaultBranch = main\n[core]\n\tautocrlf = false\n");
        _environment = new()
        {
            ["PATH"] = _bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
            ["HOOK_LOG"] = Log.Replace('\\', '/'),

            // The developer's own settings, such as a global core.hooksPath, stay out of it.
            ["GIT_CONFIG_GLOBAL"] = Path.Combine(_root, "gitconfig"),
            ["GIT_CONFIG_NOSYSTEM"] = "1",
        };
        Directory.CreateDirectory(_repository);
        Git("init", "-q");
    }

    protected string Log => Path.Combine(_root, "log.txt");

    public void Dispose()
    {
        // Git marks its object files read-only, which stops Windows deleting them.
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
    }

    protected string Install(string workflow)
    {
        Write(_repository, "build.loom.json", workflow);
        var output = Loom(_repository, "hooks", "install");

        // A workflow file that's staged affects every target.
        Git("add", "build.loom.json");
        Git("commit", "-q", "--no-verify", "-m", "workflow");
        if (File.Exists(Log))
        {
            File.Delete(Log);
        }

        return output;
    }

    protected string Commit(params string[] files)
    {
        foreach (var file in files.Where(file => !File.Exists(Path.Combine(_repository, file))))
        {
            Write(_repository, file, file);
        }

        Git(["add", .. files]);
        return Git("commit", "-q", "-m", "files");
    }

    protected void Hook(string name, string script) => Write(_repository, ".git/hooks/" + name, "#!/bin/sh\n" + script + "\n", executable: true);

    /// <summary>What has run since the last call.</summary>
    protected string[] Ran()
    {
        if (!File.Exists(Log))
        {
            return [];
        }

        var lines = File.ReadAllLines(Log);
        File.Delete(Log);
        return lines;
    }

    protected string Git(params string[] arguments) => Succeeds(Run("git", _repository, arguments));

    protected string Loom(string directory, params string[] arguments) => Succeeds(RunLoom(directory, arguments));

    protected (int ExitCode, string Output) RunLoom(string directory, params string[] arguments) =>
        Run("dotnet", directory, [Path.Combine(AppContext.BaseDirectory, "loom.dll"), .. arguments]);

    private static string Succeeds((int ExitCode, string Output) result)
    {
        Assert.True(result.ExitCode == 0, result.Output);
        return result.Output.Trim();
    }

    protected (int ExitCode, string Output) Run(string program, string directory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(program)
        {
            WorkingDirectory = directory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        foreach (var name in RepositoryPaths.SdkVariables)
        {
            startInfo.Environment.Remove(name);
        }

        foreach (var (name, value) in _environment)
        {
            startInfo.Environment[name] = value;
        }

        using var process = Process.Start(startInfo)!;
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output + error.Result);
    }

    protected static void Write(string directory, string file, string text, bool executable = false)
    {
        var path = Path.Combine(directory, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        if (executable && !OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
