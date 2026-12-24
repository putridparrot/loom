namespace Loom.Core;

/// <summary>A CI system whose logging commands Loom can emit: annotations for failures and skipped targets, and a collapsible log group per step.</summary>
public enum CiSystem
{
    /// <summary>Plain console output.</summary>
    None,

    /// <summary>Azure Pipelines <c>##vso[...]</c> and <c>##[group]</c> logging commands.</summary>
    AzurePipelines,

    /// <summary>GitHub Actions <c>::error::</c>, <c>::warning::</c> and <c>::group::</c> workflow commands.</summary>
    GitHubActions,
}

public static class CiEnvironment
{
    /// <summary>
    /// The branch this pull request build would merge into, as a checkout with the full history has
    /// it, e.g. <c>origin/main</c>; null when this isn't a pull request build.
    /// </summary>
    internal static string? PullRequestTarget()
    {
        var branch = Detect() switch
        {
            // refs/heads/main for a repository in Azure DevOps, plain main for one in GitHub.
            CiSystem.AzurePipelines => Environment.GetEnvironmentVariable("SYSTEM_PULLREQUEST_TARGETBRANCH"),
            CiSystem.GitHubActions => Environment.GetEnvironmentVariable("GITHUB_BASE_REF"),
            _ => null,
        };

        const string Heads = "refs/heads/";
        return string.IsNullOrWhiteSpace(branch) ? null
            : "origin/" + (branch.StartsWith(Heads, StringComparison.Ordinal) ? branch[Heads.Length..] : branch);
    }

    /// <summary>
    /// The CI system this process runs under, from the variables each one sets on every run:
    /// <c>TF_BUILD=True</c> for Azure Pipelines, <c>GITHUB_ACTIONS=true</c> for GitHub Actions.
    /// </summary>
    public static CiSystem Detect()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("TF_BUILD"), "True", StringComparison.OrdinalIgnoreCase))
        {
            return CiSystem.AzurePipelines;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), "true", StringComparison.OrdinalIgnoreCase))
        {
            return CiSystem.GitHubActions;
        }

        return CiSystem.None;
    }
}

/// <summary>Writes one CI system's logging commands. Every line goes through <see cref="ConsoleOutput"/>, so it can't land in the middle of a log line.</summary>
internal abstract class CiReporter
{
    public static CiReporter For(CiSystem system) => system switch
    {
        CiSystem.AzurePipelines => new AzurePipelinesReporter(),
        CiSystem.GitHubActions => new GitHubActionsReporter(),
        _ => new NoCiReporter(),
    };

    /// <summary>Which CI system this writes for.</summary>
    public abstract CiSystem System { get; }

    public abstract void Error(string message);

    public abstract void Warning(string message);

    public abstract void BeginGroup(string name);

    public abstract void EndGroup();

    /// <summary>
    /// Makes a variable available to later steps of the CI pipeline, masked when <paramref name="secret"/>.
    /// Returns false when this CI system can't take it.
    /// </summary>
    public abstract bool SetOutput(string name, string value, bool secret);

    /// <summary>Sets the CI run's build number. Returns false when this CI system has none to set.</summary>
    public virtual bool SetBuildNumber(string number) => false;

    /// <summary>Adds a tag to the CI run. Returns false when this CI system has no tags.</summary>
    public virtual bool AddBuildTag(string tag) => false;

    /// <summary>
    /// Publishes VSTest (<c>.trx</c>) result files to the CI system's own test reporting, as a run titled
    /// <paramref name="title"/>. Returns false when this CI system has none to publish to.
    /// </summary>
    public virtual bool PublishTestResults(IReadOnlyList<string> resultFiles, string title) => false;

    /// <summary>
    /// Publishes a Cobertura coverage report to the CI system's own coverage reporting. Returns
    /// false when this CI system has none to publish to.
    /// </summary>
    public virtual bool PublishCoverage(string coberturaFile, Action<string> warn) => false;

    /// <summary>Adds markdown to the CI run's summary page. Returns false when this CI system has none.</summary>
    public virtual bool AppendSummary(string markdown) => false;

    /// <summary>Called once when the run has finished, for anything to send to the CI system at the end.</summary>
    public virtual void FinishRun()
    {
    }

    /// <summary>A group name must stay on one line.</summary>
    protected static string OneLine(string value) => value.ReplaceLineEndings(" ");

    private sealed class NoCiReporter : CiReporter
    {
        public override CiSystem System => CiSystem.None;

        public override bool SetOutput(string name, string value, bool secret) => false;

        public override void Error(string message)
        {
        }

        public override void Warning(string message)
        {
        }

        public override void BeginGroup(string name)
        {
        }

        public override void EndGroup()
        {
        }
    }

    private sealed class AzurePipelinesReporter : CiReporter
    {
        public override CiSystem System => CiSystem.AzurePipelines;

        public override void Error(string message) => AzureDevOpsLogging.LogIssue("error", message);

        public override void Warning(string message) => AzureDevOpsLogging.LogIssue("warning", message);

        public override void BeginGroup(string name) => ConsoleOutput.WriteLine($"##[group]{OneLine(name)}");

        public override void EndGroup() => ConsoleOutput.WriteLine("##[endgroup]");

        // Once for later steps of the same job, as $(name), and once as an output variable for other
        // jobs, as $(step.name) or dependencies.job.outputs['step.name'].
        public override bool SetOutput(string name, string value, bool secret)
        {
            var flags = secret ? ";issecret=true" : "";
            var data = AzureDevOpsLogging.EscapeData(value);
            ConsoleOutput.WriteLine($"##vso[task.setvariable variable={name}{flags}]{data}");
            ConsoleOutput.WriteLine($"##vso[task.setvariable variable={name};isoutput=true{flags}]{data}");
            return true;
        }

        // Shown as the run's name, and $(Build.BuildNumber) in later steps and jobs.
        public override bool SetBuildNumber(string number)
        {
            ConsoleOutput.WriteLine($"##vso[build.updatebuildnumber]{AzureDevOpsLogging.EscapeData(number)}");
            return true;
        }

        // Shown on the run, and used to filter runs and to trigger release pipelines.
        public override bool AddBuildTag(string tag)
        {
            ConsoleOutput.WriteLine($"##vso[build.addbuildtag]{AzureDevOpsLogging.EscapeData(tag)}");
            return true;
        }

        // The Tests tab: the agent reads the files and uploads them, as the PublishTestResults task does.
        public override bool PublishTestResults(IReadOnlyList<string> resultFiles, string title)
        {
            if (resultFiles.Count == 0)
            {
                return false;
            }

            var files = string.Join(',', resultFiles.Select(AzureDevOpsLogging.EscapeProperty));
            ConsoleOutput.WriteLine(
                $"##vso[results.publish type=VSTest;runTitle={AzureDevOpsLogging.EscapeProperty(OneLine(title))};publishRunAttachments=true;resultFiles={files};]");
            return true;
        }

        private readonly object _coverageLock = new();
        private string? _coveragePublished;

        // The Code Coverage tab and the run's summary. A job shows one coverage report, the last
        // published, so a second one in the same run is worth a warning: it hides the first.
        public override bool PublishCoverage(string coberturaFile, Action<string> warn)
        {
            lock (_coverageLock)
            {
                if (_coveragePublished is not null && !string.Equals(_coveragePublished, coberturaFile, StringComparison.Ordinal))
                {
                    warn($"Azure Pipelines shows one coverage report per job, so '{coberturaFile}' replaces '{_coveragePublished}'. To show them together, test the projects in one dotnet-test step, or publish every report with PublishCodeCoverageResults@2.");
                }

                _coveragePublished = coberturaFile;
                ConsoleOutput.WriteLine(
                    $"##vso[codecoverage.publish codecoveragetool=Cobertura;summaryfile={AzureDevOpsLogging.EscapeProperty(coberturaFile)};]");
            }

            return true;
        }

        private readonly object _summaryLock = new();
        private string? _summaryFile;

        // The run's summary page takes whole markdown files (##vso[task.uploadsummary]), each its own
        // section, so the run's markdown collects in one file that is uploaded when the run finishes.
        // It goes in the agent's temp folder, which the agent empties after the job. Without one, as
        // when --ci azure is given on a developer's machine, there's no agent to upload it to.
        public override bool AppendSummary(string markdown)
        {
            lock (_summaryLock)
            {
                if (_summaryFile is null)
                {
                    if (Environment.GetEnvironmentVariable("AGENT_TEMPDIRECTORY") is not { Length: > 0 } temp)
                    {
                        return false;
                    }

                    var directory = Directory.CreateDirectory(Path.Combine(temp, "loom-" + Guid.NewGuid().ToString("N")));
                    _summaryFile = Path.Combine(directory.FullName, "Loom.md");
                }

                File.AppendAllText(_summaryFile, markdown.ReplaceLineEndings("\n").TrimEnd('\n') + "\n\n");
            }

            return true;
        }

        public override void FinishRun()
        {
            lock (_summaryLock)
            {
                if (_summaryFile is not null)
                {
                    ConsoleOutput.WriteLine($"##vso[task.uploadsummary]{AzureDevOpsLogging.EscapeData(_summaryFile)}");
                }
            }
        }
    }

    private sealed class GitHubActionsReporter : CiReporter
    {
        public override CiSystem System => CiSystem.GitHubActions;

        public override void Error(string message) => ConsoleOutput.WriteLine($"::error::{Escape(message)}");

        public override void Warning(string message) => ConsoleOutput.WriteLine($"::warning::{Escape(message)}");

        public override void BeginGroup(string name) => ConsoleOutput.WriteLine($"::group::{Escape(OneLine(name))}");

        public override void EndGroup() => ConsoleOutput.WriteLine("::endgroup::");

        // A step output: steps.<id>.outputs.<name>. A secret is masked first, line by line, since
        // GitHub masks each line of a multi-line value separately.
        public override bool SetOutput(string name, string value, bool secret)
        {
            var path = Environment.GetEnvironmentVariable("GITHUB_OUTPUT");
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            if (secret)
            {
                foreach (var line in value.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0))
                {
                    ConsoleOutput.WriteLine($"::add-mask::{Escape(line)}");
                }
            }

            var delimiter = "loom_" + Guid.NewGuid().ToString("N");
            File.AppendAllText(path, $"{name}<<{delimiter}\n{value}\n{delimiter}\n");
            return true;
        }

        // The job's summary page. Steps can run at once, so one writes at a time.
        public override bool AppendSummary(string markdown)
        {
            var path = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            lock (SummaryLock)
            {
                File.AppendAllText(path, markdown.ReplaceLineEndings("\n").TrimEnd('\n') + "\n\n");
            }

            return true;
        }

        private static readonly object SummaryLock = new();

        // https://github.com/actions/toolkit/blob/main/packages/core/src/command.ts (escapeData)
        private static string Escape(string value) => value
            .Replace("%", "%25", StringComparison.Ordinal)
            .Replace("\r", "%0D", StringComparison.Ordinal)
            .Replace("\n", "%0A", StringComparison.Ordinal);
    }
}

/// <summary>
/// Wraps each step's log lines in a CI log group. Groups can't nest or overlap, so a step gets a
/// group only while it is the only step running: when a second one starts, the open group is
/// closed, and steps that run alongside others log ungrouped. Every line in a group is then
/// that step's own.
/// </summary>
internal sealed class CiStepGroups(CiReporter reporter)
{
    private readonly object _lock = new();
    private int _running;
    private object? _owner;

    public IDisposable Begin(string stepName)
    {
        var token = new object();
        lock (_lock)
        {
            _running++;
            if (_running == 1)
            {
                reporter.BeginGroup(stepName);
                _owner = token;
            }
            else if (_owner is not null)
            {
                reporter.EndGroup();
                _owner = null;
            }
        }

        return new Releaser(this, token);
    }

    private void End(object token)
    {
        lock (_lock)
        {
            _running--;
            if (ReferenceEquals(_owner, token))
            {
                reporter.EndGroup();
                _owner = null;
            }
        }
    }

    private sealed class Releaser(CiStepGroups groups, object token) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                groups.End(token);
            }
        }
    }
}
