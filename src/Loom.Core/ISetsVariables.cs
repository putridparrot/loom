namespace Loom.Core;

/// <summary>
/// A task that sets workflow variables for later steps, saying which ones before it runs, so
/// <c>--dry-run</c> lists them and knows that a later step's <c>$(name)</c> will be defined. Without it, a task is
/// taken to set none; an inline step may set any, so what it might set is "unknown until run".
/// </summary>
public interface ISetsVariables
{
    /// <summary>
    /// The names of the variables the step will set.
    /// </summary>
    /// <param name="inputs">The step's string inputs as written, before <c>$(name)</c> is expanded, keyed ignoring case.</param>
    IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs);
}
