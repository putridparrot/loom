using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Loom.Core;

namespace Loom.Cli;

/// <summary><c>loom hooks</c>: installs git hooks that run a workflow's targets, and runs them.</summary>
/// <param name="runWorkflow">Runs a workflow of either kind, given <c>loom run</c>'s arguments.</param>
internal sealed class HooksCommand(Func<string[], Task<int>> runWorkflow)
{
    private const string HooksPath = ".loom/hooks";

    // In every script Loom writes, so it only ever replaces or removes its own.
    private const string Marker = "# Written by 'loom hooks install', which replaces it.";
    private const string PreviousSetting = "loom.previousHooksPath";
    private const string Usage = "Usage: loom hooks install [<file>] [--force] | uninstall | list [<file>] | run <hook> [<file>] [--verbose]";

    // What git sets for a hook. Left in place, a target's own git commands, in a repository a test
    // makes for example, would act on this one.
    private static readonly string[] GitVariables =
        ["GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_PREFIX", "GIT_COMMON_DIR", "GIT_OBJECT_DIRECTORY", "GIT_ALTERNATE_OBJECT_DIRECTORIES"];

    public async Task<int> ExecuteAsync(string[] args)
    {
        // What follows "--" is git's, for the hook.
        var separator = Array.IndexOf(args, "--");
        var hookArguments = separator < 0 ? [] : args[(separator + 1)..];
        var own = (separator < 0 ? args : args[..separator]).ToList();
        var force = own.Remove("--force");
        var verbose = own.Remove("--verbose");
        if (own.FirstOrDefault(argument => argument.StartsWith('-')) is { } option)
        {
            throw new LoomException($"Unknown option '{option}' for 'loom hooks'. {Usage}");
        }

        return own switch
        {
            ["install"] => await InstallAsync(FindWorkflow(), force),
            ["install", var file] => await InstallAsync(file, force),
            ["uninstall"] => Uninstall(),
            ["list"] => await ListAsync(FindWorkflow()),
            ["list", var file] => await ListAsync(file),
            ["run", var hook] => await RunAsync(hook, FindWorkflow(), hookArguments, verbose),
            ["run", var hook, var file] => await RunAsync(hook, file, hookArguments, verbose),
            _ => throw new LoomException(Usage),
        };
    }

    private static string FindWorkflow()
    {
        var files = Directory.GetFiles(".", "*.loom.cs").Concat(Directory.GetFiles(".", "*.loom.json")).Select(file => Path.GetFileName(file)!).Order().ToList();
        return files.Count switch
        {
            1 => files[0],
            0 => throw new LoomException("There's no *.loom.cs or *.loom.json file here; name the workflow file."),
            _ => throw new LoomException($"There's more than one workflow here; name one: {string.Join(", ", files)}."),
        };
    }

    private async Task<int> InstallAsync(string file, bool force)
    {
        var (fullPath, folder) = Locate(file);
        var root = Git(folder, "rev-parse", "--show-toplevel");
        var hooks = await ReadHooksAsync(fullPath);
        if (hooks.Count == 0)
        {
            throw new LoomException($"'{file}' has no hooks. Add some with .Hook(\"pre-commit\", \"lint\"), or \"hooks\" in JSON.");
        }

        var current = TryGit(root, "config", "--get", "core.hooksPath");
        if (current is not null && current != HooksPath && !force)
        {
            throw new LoomException(
                $"Git already takes its hooks from '{current}' (core.hooksPath), so another tool, such as Husky, may have set them up. "
                + "Remove it first, or use --force to replace it: its hooks won't run, and 'loom hooks uninstall' puts it back.");
        }

        var directory = Path.Combine(root, HooksPath);
        Directory.CreateDirectory(directory);
        var foreign = Directory.GetFiles(directory).Where(path => Path.GetFileName(path) != ".gitignore" && !IsOurs(path)).Select(path => Path.GetFileName(path)!).ToList();
        if (foreign.FirstOrDefault(hooks.ContainsKey) is { } clash && !force)
        {
            throw new LoomException($"'{HooksPath}/{clash}' wasn't written by Loom. Move it, or use --force to replace it.");
        }

        RemoveOurs(directory);
        File.WriteAllText(Path.Combine(directory, ".gitignore"), "*\n");

        // Git now looks only in this folder, so every hook that worked before needs a script here.
        var existing = ExistingHooks(root);
        var workflow = Git(folder, "rev-parse", "--show-prefix") + Path.GetFileName(fullPath);
        var command = UsesToolManifest(root) ? "dotnet loom" : "loom";
        foreach (var hook in hooks.Keys)
        {
            WriteScript(Path.Combine(directory, hook), HookScript(hook, workflow, command));
        }

        foreach (var hook in existing.Where(hook => !hooks.ContainsKey(hook) && !foreign.Contains(hook)))
        {
            WriteScript(Path.Combine(directory, hook), PassOnScript(hook));
        }

        // Only a setting of this repository's needs putting back; one from elsewhere shows through again.
        if (TryGit(root, "config", "--local", "--get", "core.hooksPath") is { } local && local != HooksPath)
        {
            Git(root, "config", "--local", PreviousSetting, local);
        }

        Git(root, "config", "--local", "core.hooksPath", HooksPath);

        Console.WriteLine($"Installed git hooks in {HooksPath}, for this clone:");
        PrintHooks(hooks);
        if (existing.Count > 0)
        {
            Console.WriteLine($"The hooks already in .git/hooks still run, before Loom's: {string.Join(", ", existing)}.");
        }

        return 0;
    }

    private static int Uninstall()
    {
        var root = Git(Directory.GetCurrentDirectory(), "rev-parse", "--show-toplevel");
        if (TryGit(root, "config", "--local", "--get", "core.hooksPath") != HooksPath)
        {
            Console.WriteLine("Loom's git hooks aren't installed here.");
            return 0;
        }

        if (TryGit(root, "config", "--local", "--get", PreviousSetting) is { } previous)
        {
            Git(root, "config", "--local", "core.hooksPath", previous);
            Git(root, "config", "--local", "--unset", PreviousSetting);
        }
        else
        {
            Git(root, "config", "--local", "--unset", "core.hooksPath");
        }

        var directory = Path.Combine(root, HooksPath);
        if (Directory.Exists(directory))
        {
            RemoveOurs(directory);
            if (Directory.GetFileSystemEntries(directory) is [var only] && Path.GetFileName(only) == ".gitignore")
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        Console.WriteLine("Removed Loom's git hooks. Any in .git/hooks run as they did before.");
        return 0;
    }

    private async Task<int> ListAsync(string file)
    {
        var (fullPath, folder) = Locate(file);
        var hooks = await ReadHooksAsync(fullPath);
        if (hooks.Count == 0)
        {
            Console.WriteLine($"'{file}' has no hooks.");
            return 0;
        }

        PrintHooks(hooks);
        var root = Git(folder, "rev-parse", "--show-toplevel");
        var installed = TryGit(root, "config", "--get", "core.hooksPath") == HooksPath;
        var missing = hooks.Keys.Where(hook => !installed || !File.Exists(Path.Combine(root, HooksPath, hook))).ToList();
        Console.WriteLine(missing.Count == 0 ? "All installed."
            : $"Not installed: {string.Join(", ", missing)}. Run 'loom hooks install{(file == Path.GetFileName(file) ? "" : " " + file)}'.");
        return 0;
    }

    private async Task<int> RunAsync(string hook, string file, string[] hookArguments, bool verbose)
    {
        // The workflow checks this too, but starting a C# one only to find out takes a second or two.
        if (GitHooks.TurnedOff)
        {
            return 0;
        }

        if (!File.Exists(file))
        {
            // On a branch from before the workflow was added, say.
            Console.Error.WriteLine($"loom: '{file}' isn't here, so the {hook} hook didn't run.");
            return 0;
        }

        // Git's paths are relative to where the hook starts, so read these before moving to the workflow's folder.
        if (GitHooks.WithMessageFile.Contains(hook) && hookArguments.Length > 0)
        {
            hookArguments[0] = Path.GetFullPath(hookArguments[0]);
        }

        var index = Environment.GetEnvironmentVariable("GIT_INDEX_FILE");
        Environment.SetEnvironmentVariable(GitHooks.IndexVariable, string.IsNullOrEmpty(index) ? null : Path.GetFullPath(index));
        foreach (var variable in GitVariables)
        {
            Environment.SetEnvironmentVariable(variable, null);
        }

        var (fullPath, folder) = Locate(file);
        Environment.CurrentDirectory = folder;
        return await runWorkflow([Path.GetFileName(fullPath), "--hook", hook, .. verbose ? (string[])["--verbose"] : [], .. hookArguments.SelectMany(argument => (string[])["--hook-arg", argument])]);
    }

    private static (string FullPath, string Folder) Locate(string file)
    {
        var fullPath = Path.GetFullPath(file);
        return File.Exists(fullPath)
            ? (fullPath, Path.GetDirectoryName(fullPath)!)
            : throw new LoomException($"Workflow file not found: '{file}'.");
    }

    /// <summary>Each hook the workflow has, with its targets, from <c>--list --json</c>, which both kinds of workflow have.</summary>
    private async Task<IReadOnlyDictionary<string, string[]>> ReadHooksAsync(string workflow)
    {
        var (exitCode, output) = CSharpWorkflow.IsCSharp(workflow)
            ? await CSharpWorkflow.CaptureAsync(workflow, ["--list", "--json"])
            : await CaptureAsync([workflow, "--list", "--json"]);
        if (exitCode != 0)
        {
            // dotnet writes a C# workflow's compile errors to standard output.
            Console.Error.Write(output);
            throw new LoomException($"Couldn't read the hooks from '{Path.GetFileName(workflow)}' (exit code {exitCode}).");
        }

        try
        {
            using var json = JsonDocument.Parse(output);
            if (!json.RootElement.TryGetProperty("hooks", out var hooks))
            {
                throw new LoomException($"'{Path.GetFileName(workflow)}' uses a version of Loom without hooks; it needs 0.12.0 or later.");
            }

            var targets = json.RootElement.GetProperty("targets").EnumerateArray()
                .Select(target => target.GetProperty("name").GetString()!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var result = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var hook in hooks.EnumerateArray())
            {
                var name = hook.GetProperty("name").GetString()!;
                result[name] = [.. hook.GetProperty("targets").EnumerateArray().Select(target => target.GetString()!)];
                if (result[name].FirstOrDefault(target => !targets.Contains(target)) is { } unknown)
                {
                    throw new LoomException($"The {name} hook runs '{unknown}', which isn't a target. Available targets: {string.Join(", ", targets.Order())}");
                }
            }

            return result;
        }
        catch (JsonException ex)
        {
            throw new LoomException($"Couldn't read the hooks from '{Path.GetFileName(workflow)}': {ex.Message}");
        }
    }

    private async Task<(int ExitCode, string Output)> CaptureAsync(string[] args)
    {
        var console = Console.Out;
        var output = new StringWriter();
        Console.SetOut(output);
        try
        {
            return (await runWorkflow(args), output.ToString());
        }
        finally
        {
            Console.SetOut(console);
        }
    }

    private static void PrintHooks(IReadOnlyDictionary<string, string[]> hooks)
    {
        var width = hooks.Keys.Max(hook => hook.Length);
        foreach (var (hook, targets) in hooks)
        {
            Console.WriteLine($"  {hook.PadRight(width)}  {string.Join(", ", targets)}");
        }
    }

    private static List<string> ExistingHooks(string root)
    {
        var directory = Path.Combine(Path.GetFullPath(Git(root, "rev-parse", "--git-common-dir"), root), "hooks");
        // Not only the hooks Loom can run: all of them stop when git looks elsewhere. Samples have an extension.
        return Directory.Exists(directory)
            ? Directory.GetFiles(directory).Where(CanRun).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal).ToList()
            : [];

        static bool CanRun(string path) => !Path.HasExtension(path)
            && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0);
    }

    // 'dotnet loom' runs the version the repository pins, if it does.
    private static bool UsesToolManifest(string root) =>
        new[] { Path.Combine(root, ".config", "dotnet-tools.json"), Path.Combine(root, "dotnet-tools.json") }
            .Any(manifest => File.Exists(manifest) && File.ReadAllText(manifest).Contains("\"loomrunner.cli\"", StringComparison.OrdinalIgnoreCase));

    private static bool IsOurs(string script) => File.ReadLines(script).Take(2).Contains(Marker);

    private static void RemoveOurs(string directory)
    {
        foreach (var file in Directory.GetFiles(directory).Where(file => Path.GetFileName(file) != ".gitignore" && IsOurs(file)))
        {
            File.Delete(file);
        }
    }

    // Git for Windows runs hooks with its own sh, so one script does everywhere.
    internal static string HookScript(string hook, string workflow, string command)
    {
        // Git writes to these hooks' standard input, and both the hook there was and Loom need to read it.
        var readsInput = hook is "pre-push" or "post-rewrite";
        var pipe = readsInput ? "{ [ -z \"$input\" ] || printf '%s\\n' \"$input\"; } | " : "";
        var quoted = "'" + workflow.Replace("'", "'\\''") + "'";
        var program = command.Split(' ')[0];
        return $$"""
            #!/bin/sh
            {{Marker}}
            {{(readsInput ? "input=$(cat)\n" : "")}}previous="$(git rev-parse --git-common-dir)/hooks/{{hook}}"
            if [ -x "$previous" ]; then
              {{pipe}}"$previous" "$@" || exit $?
            fi
            [ "$LOOM_HOOKS" = "0" ] && exit 0

            # A git client that isn't started from a terminal may not have the .NET tools on its PATH.
            PATH="$PATH:$HOME/.dotnet/tools"
            if ! command -v {{program}} >/dev/null 2>&1; then
              echo "{{hook}}: '{{program}}' isn't on the PATH, so Loom's hook can't run. LOOM_HOOKS=0 turns it off." >&2
              exit 1
            fi
            {{pipe}}{{command}} hooks run {{hook}} {{quoted}} -- "$@"

            """;
    }

    private static string PassOnScript(string hook) => $"""
        #!/bin/sh
        {Marker}
        # Loom has no {hook} hook, but git only looks in this folder now.
        previous="$(git rev-parse --git-common-dir)/hooks/{hook}"
        [ -x "$previous" ] || exit 0
        exec "$previous" "$@"

        """;

    private static void WriteScript(string path, string script)
    {
        File.WriteAllText(path, script.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, (UnixFileMode)Convert.ToInt32("755", 8));
        }
    }

    private static string Git(string directory, params string[] arguments)
    {
        var (exitCode, output, error) = StartGit(directory, arguments);
        return exitCode == 0 ? output : throw new LoomException($"'git {string.Join(' ', arguments)}' failed: {error}");
    }

    private static string? TryGit(string directory, params string[] arguments) =>
        StartGit(directory, arguments) is (0, { Length: > 0 } output, _) ? output : null;

    private static (int ExitCode, string Output, string Error) StartGit(string directory, string[] arguments)
    {
        // Git writes paths in UTF-8 whatever the console uses.
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, output.Trim(), error.Result.Trim());
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new LoomException($"Could not start git: {ex.Message}");
        }
    }
}
