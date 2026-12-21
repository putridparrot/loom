namespace Loom.Core;

/// <summary>
/// A single configured step: display name, the task to run, its inputs, how many extra times
/// to retry it on failure, and an optional max duration per attempt (a timed-out attempt
/// counts against <see cref="Retries"/> the same as a thrown exception would). The wait before
/// each retry starts at <see cref="RetryDelay"/> and doubles; null retries immediately.
/// <see cref="ListInputs"/> holds the inputs given as lists. A step with a <see cref="Condition"/>
/// runs only when it returns true; one with <see cref="ContinueOnError"/> may fail without failing its target.
/// </summary>
public sealed record StepDefinition(
    string DisplayName,
    ITask Task,
    Dictionary<string, string> Inputs,
    int Retries = 0,
    TimeSpan? Timeout = null,
    TimeSpan? RetryDelay = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? ListInputs = null,
    Func<WorkflowContext, bool>? Condition = null,
    bool ContinueOnError = false);
