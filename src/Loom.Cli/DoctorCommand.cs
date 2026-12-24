using System.Text.RegularExpressions;
using Loom.Core;

namespace Loom.Cli;

/// <summary><c>loom doctor</c>: checks that this machine can run a workflow, which does the checking itself (<c>--doctor</c>).</summary>
/// <param name="runWorkflow">Runs a workflow of either kind, given <c>loom run</c>'s arguments.</param>
internal sealed partial class DoctorCommand(Func<string[], Task<int>> runWorkflow)
{
    private const string Usage = "Usage: loom doctor [<file>] [--target <name>] [--environment <name>] [--set <name=value>] [--json]";

    /// <summary>The first version of the packages whose workflows have <c>--doctor</c>.</summary>
    private static readonly Version Since = new(0, 14, 0);

    public async Task<int> ExecuteAsync(string[] args)
    {
        if (args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine(Usage);
            return 0;
        }

        var (file, options) = args is [var first, .. var rest] && !first.StartsWith('-') ? (first, rest) : (WorkflowFiles.Only(), args);
        if (!CSharpWorkflow.IsCSharp(file))
        {
            return await runWorkflow([file, "--doctor", .. options]);
        }

        if (!File.Exists(file))
        {
            throw new LoomException($"Workflow file not found: '{file}'.");
        }

        // What stops a C# workflow starting has to be found from here.
        if (await CheckItCanStartAsync(file) is { } problem)
        {
            return new DoctorReport(Path.GetFileName(file), "it", [problem], ["what its targets need, since the workflow can't start to say"])
                .Print(options.Contains("--json"));
        }

        Environment.SetEnvironmentVariable(LoomVersion.CliVariable, LoomVersion.Package);
        return await runWorkflow([file, "--doctor", .. options]);
    }

    private static async Task<DoctorCheck?> CheckItCanStartAsync(string file)
    {
        if (Programs.Locate("dotnet") is null)
        {
            return new DoctorCheck(DotNetSdk.CheckName, DoctorStatus.Fail, "not found; a C# workflow needs it", Programs.Fix("dotnet"));
        }

        var sdk = await DotNetSdk.CheckAsync(Directory.GetCurrentDirectory(), SystemProcessRunner.Instance, minimum: 10, CancellationToken.None);
        if (sdk.Status == DoctorStatus.Fail)
        {
            return sdk;
        }

        return TooOld(File.ReadLines(file)) is { } version
            ? new DoctorCheck(
                "Loom",
                DoctorStatus.Fail,
                $"the workflow uses {version}, which can't be checked; that came in {Since}",
                $"Change its #:package lines to {Since} or later.")
            : null;
    }

    /// <summary>The Loom version a workflow's <c>#:package</c> lines ask for, if it's one without <c>--doctor</c>.</summary>
    internal static string? TooOld(IEnumerable<string> lines) => lines
        .Select(line => LoomPackage().Match(line))
        .Where(match => match.Success)
        .Select(match => match.Groups["version"].Value)
        .FirstOrDefault(version => LoomVersion.Parse(version) is { } parsed && parsed < Since);

    [GeneratedRegex(@"^\s*#:package\s+LoomRunner(\.[\w.]+)?@(?<version>\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex LoomPackage();
}
