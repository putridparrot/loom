namespace Loom.Core;

/// <summary>
/// A text option on a task, which may contain <c>$(name)</c> tokens. It converts from a plain
/// string when the workflow is built, but tokens are only expanded when the step runs, so they
/// see values set by earlier steps.
/// </summary>
public readonly record struct InputString(string? Template)
{
    public bool IsSet => !string.IsNullOrWhiteSpace(Template);

    public static implicit operator InputString(string? template) => new(template);

    public override string ToString() => Template ?? "";

    internal string Expand(StepContext context) => VariableExpander.Expand(Template ?? "", context.Workflow.Variables);
}
