namespace Loom.Core;

/// <summary>Command-line options accepted by a code-first <see cref="Workflow"/> when run via <c>dotnet run workflow.loom.cs -- ...</c>.</summary>
public sealed class RunArguments
{
    public string? WorkingDirectory { get; init; }

    public string? Target { get; init; }

    public string? OnlyStep { get; init; }

    public bool Verbose { get; init; }

    /// <summary>Overrides the workflow's own <c>ContinueOnError</c> default when set: <c>--continue-on-error</c> forces true, <c>--fail-fast</c> forces false.</summary>
    public bool? ContinueOnError { get; init; }

    /// <summary>Print the resolved plan (which targets/steps would run, and in what order/concurrency) without executing anything.</summary>
    public bool DryRun { get; init; }

    /// <summary>Overrides auto-detection (the <c>TF_BUILD</c> environment variable) of whether to emit Azure Pipelines logging commands: <c>--ado</c> forces on, <c>--no-ado</c> forces off.</summary>
    public bool? AzureDevOps { get; init; }

    public Dictionary<string, string> VariableOverrides { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public static RunArguments Parse(string[] args)
    {
        string? workingDirectory = null;
        string? target = null;
        string? onlyStep = null;
        var verbose = false;
        bool? continueOnError = null;
        var dryRun = false;
        bool? azureDevOps = null;
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--target":
                    target = RequireValue(args, ref i, "--target");
                    break;

                case "--environment":
                    overrides["environment"] = RequireValue(args, ref i, "--environment");
                    break;

                case "--set":
                    var assignment = RequireValue(args, ref i, "--set");
                    var separatorIndex = assignment.IndexOf('=');
                    if (separatorIndex <= 0)
                    {
                        throw new LoomException($"--set expects 'key=value', got '{assignment}'.");
                    }

                    overrides[assignment[..separatorIndex]] = assignment[(separatorIndex + 1)..];
                    break;

                case "--step":
                    onlyStep = RequireValue(args, ref i, "--step");
                    break;

                case "--working-directory":
                    workingDirectory = RequireValue(args, ref i, "--working-directory");
                    break;

                case "--verbose":
                    verbose = true;
                    break;

                case "--continue-on-error":
                    continueOnError = true;
                    break;

                case "--fail-fast":
                    continueOnError = false;
                    break;

                case "--dry-run":
                    dryRun = true;
                    break;

                case "--ado":
                    azureDevOps = true;
                    break;

                case "--no-ado":
                    azureDevOps = false;
                    break;

                default:
                    throw new LoomException($"Unexpected argument '{args[i]}'.");
            }
        }

        return new RunArguments
        {
            WorkingDirectory = workingDirectory is null ? null : Path.GetFullPath(workingDirectory),
            Target = target,
            OnlyStep = onlyStep,
            Verbose = verbose,
            ContinueOnError = continueOnError,
            DryRun = dryRun,
            AzureDevOps = azureDevOps,
            VariableOverrides = overrides,
        };
    }

    private static string RequireValue(string[] args, ref int index, string optionName)
    {
        if (index + 1 >= args.Length)
        {
            throw new LoomException($"Option '{optionName}' requires a value.");
        }

        index++;
        return args[index];
    }
}
