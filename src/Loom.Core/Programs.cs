namespace Loom.Core;

/// <summary>A program some of a run's steps start.</summary>
/// <param name="Name">As the step gives it: a name to look for on the <c>PATH</c>, or a path.</param>
/// <param name="Path">Where it is; null if it isn't on this machine.</param>
/// <param name="NeededBy">The targets with a step that starts it.</param>
/// <param name="Conditional">Those of them that only do if a condition holds.</param>
internal sealed record ProgramNeed(string Name, string? Path, IReadOnlyList<string> NeededBy, IReadOnlyList<string> Conditional)
{
    /// <summary>Whether <see cref="Name"/> is a path, which an earlier step may yet make.</summary>
    public bool IsPath => Programs.IsPath(Name);
}

/// <summary>Finds the programs that steps start, where <see cref="ProcessRunner"/> would.</summary>
internal static class Programs
{
    // The ones worth a link; the names people type rarely are what they'd search for.
    private static readonly Dictionary<string, (string Name, string Url)> Installers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["git"] = ("Git", "https://git-scm.com/downloads"),
        ["dotnet"] = ("the .NET SDK", "https://dotnet.microsoft.com/download"),
        ["docker"] = ("Docker", "https://docs.docker.com/get-started/get-docker/"),
        ["az"] = ("the Azure CLI", "https://learn.microsoft.com/cli/azure/install-azure-cli"),
        ["gh"] = ("the GitHub CLI", "https://cli.github.com"),
        ["node"] = ("Node.js", "https://nodejs.org/en/download"),
        ["npm"] = ("Node.js", "https://nodejs.org/en/download"),
        ["npx"] = ("Node.js", "https://nodejs.org/en/download"),
        ["helm"] = ("Helm", "https://helm.sh/docs/intro/install/"),
        ["kubectl"] = ("kubectl", "https://kubernetes.io/docs/tasks/tools/"),
        ["terraform"] = ("Terraform", "https://developer.hashicorp.com/terraform/install"),
        ["pwsh"] = ("PowerShell", "https://learn.microsoft.com/powershell/scripting/install/installing-powershell"),
    };

    public static bool IsPath(string name) => name.Contains('/') || (OperatingSystem.IsWindows() && name.IndexOfAny(['\\', ':']) >= 0);

    /// <summary>How to get a program that isn't there.</summary>
    public static string Fix(string name) => Installers.TryGetValue(name, out var installer)
        ? $"Install {installer.Name}: {installer.Url}"
        : "Install it, or add its folder to the PATH.";

    /// <summary>
    /// What the steps start, in the order they first do. Also what can't be known before the run:
    /// the inline steps, and commands with a variable that has no value yet.
    /// </summary>
    public static (IReadOnlyList<ProgramNeed> Needs, IReadOnlyList<string> Unknown) Find(
        IEnumerable<(string Target, StepDefinition Step, bool Conditional)> steps, IReadOnlyDictionary<string, string> variables)
    {
        var found = new List<(string Name, string Target, bool Conditional)>();
        var unknown = new List<string>();
        foreach (var (target, step, conditional) in steps)
        {
            var displayName = VariableExpander.ExpandOrDefault(step.DisplayName, variables);
            if (step.Task is DelegateTask)
            {
                unknown.Add($"what the inline step '{displayName}' ({target}) runs");
            }
            else if (step.Task is IRunsPrograms runs)
            {
                foreach (var program in runs.ProgramsRun(new Dictionary<string, string>(step.Inputs, StringComparer.OrdinalIgnoreCase)))
                {
                    var name = VariableExpander.ExpandOrDefault(program, variables);
                    if (VariableExpander.References(program).Any(reference => !variables.ContainsKey(reference)))
                    {
                        unknown.Add($"'{program}', which the step '{displayName}' ({target}) runs, as a variable in it has no value yet");
                    }
                    else if (!string.IsNullOrWhiteSpace(name))
                    {
                        found.Add((name, target, conditional || step.Condition is not null));
                    }
                }
            }
        }

        var needs = found
            .GroupBy(program => program.Name, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .Select(group =>
            {
                // A target that starts it both with and without a condition needs it.
                var targets = group.Select(program => program.Target).Distinct().ToList();
                var always = group.Where(program => !program.Conditional).Select(program => program.Target).ToHashSet();
                return new ProgramNeed(group.Key, Locate(group.Key), targets, targets.Where(target => !always.Contains(target)).ToList());
            })
            .ToList();
        return (needs, unknown);
    }

    /// <summary>The program's full path, or null if starting it would fail.</summary>
    public static string? Locate(string name)
    {
        var current = Directory.GetCurrentDirectory();

        // A path is relative to where Loom itself runs, not to the step's working directory.
        if (IsPath(name))
        {
            return Candidate(current, name);
        }

        var directories = new List<string> { current };
        if (OperatingSystem.IsWindows())
        {
            directories.Add(Environment.SystemDirectory);
            directories.Add(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        }

        directories.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(directory => directory.Trim('"')));
        return directories.Select(directory => Candidate(directory, name)).FirstOrDefault(path => path is not null) ?? WindowsBatchCommand.Find(name);
    }

    private static string? Candidate(string directory, string name)
    {
        try
        {
            var path = Path.GetFullPath(Path.Combine(directory, name));
            if (!OperatingSystem.IsWindows())
            {
                const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                return File.Exists(path) && (File.GetUnixFileMode(path) & execute) != 0 ? path : null;
            }

            // Windows can't start a file without an extension, such as the shell script beside npm.cmd.
            return Path.HasExtension(path) && File.Exists(path) ? path
                : File.Exists(path + ".exe") ? path + ".exe"
                : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Something on the PATH that isn't a folder's name.
            return null;
        }
    }
}
