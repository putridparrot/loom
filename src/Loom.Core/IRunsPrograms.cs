namespace Loom.Core;

/// <summary>
/// A task that starts other programs, saying which before it runs, so <c>loom doctor</c> and
/// <c>--dry-run</c> can tell whether this machine has them. Without it, a task is taken to start none.
/// </summary>
public interface IRunsPrograms
{
    /// <summary>
    /// The programs the step will start, as it would start them, e.g. <c>docker</c>. A name is looked for on the <c>PATH</c>.
    /// </summary>
    /// <param name="inputs">The step's string inputs as written, before <c>$(name)</c> is expanded, keyed ignoring case.</param>
    IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs);
}
