using System.Collections.Concurrent;
using Loom.Core;

namespace Loom.Testing;

/// <summary>
/// Runs one task the way a workflow step runs it, for a test. Give it inputs, variables and
/// secrets, run a task, then check <see cref="Logger"/>, <see cref="Processes"/> and
/// <see cref="Variables"/>:
/// <code>
/// var harness = new TaskHarness().WithInput("name", "Ada");
/// await harness.RunAsync(new GreetingTask());
/// Assert.Equal("Hello, Ada!", harness.Variables["greeting"]);
/// </code>
/// As in a real run, <c>$(name)</c> in an input is expanded from the variables (an undefined one
/// is an error), secrets are redacted from what reaches <see cref="Logger"/>, and every process the
/// task starts through <see cref="ProcessRunner"/> goes to <see cref="Processes"/> instead.
/// </summary>
public sealed class TaskHarness
{
    private readonly Dictionary<string, string> _inputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<string>> _listInputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly SecretRedactor _redactor;
    private readonly Dictionary<string, string> _overrides = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="displayName">The step's name, which appears in the messages of the errors a task throws.</param>
    public TaskHarness(string displayName = "test step")
    {
        DisplayName = displayName;
        _redactor = new SecretRedactor([], Variables);
    }

    /// <summary>The step's name, which appears in the messages of the errors a task throws.</summary>
    public string DisplayName { get; }

    /// <summary>The folder the step runs in. The current directory unless set with <see cref="InDirectory"/>.</summary>
    public string WorkingDirectory { get; private set; } = Directory.GetCurrentDirectory();

    /// <summary>What the task logged, secrets redacted, debug entries included.</summary>
    public RecordingLogger Logger { get; } = new();

    /// <summary>The processes the task asked to run. Script their exit codes and output before running the task.</summary>
    public FakeProcessRunner Processes { get; } = new();

    /// <summary>
    /// The run's variables: those given with <see cref="WithVariable"/> and <see cref="WithSecret"/>,
    /// and any the task sets for later steps. Shared by every context this harness makes.
    /// </summary>
    public ConcurrentDictionary<string, string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gives the step an input. <c>$(name)</c> in <paramref name="value"/> is expanded when the context is made.</summary>
    public TaskHarness WithInput(string name, string value)
    {
        _listInputs.Remove(name);
        _inputs[name] = value;
        return this;
    }

    /// <summary>Gives the step an input as a list, as a JSON array or <c>StepInputs.Input(name, items)</c> does.</summary>
    public TaskHarness WithInput(string name, IEnumerable<string> values)
    {
        _inputs.Remove(name);
        _listInputs[name] = [.. values];
        return this;
    }

    /// <summary>Sets a variable the step's inputs can use as <c>$(name)</c>.</summary>
    public TaskHarness WithVariable(string name, string value)
    {
        Variables[name] = value;
        return this;
    }

    /// <summary>
    /// Sets a variable and marks it secret: its value is redacted from <see cref="Logger"/>, and
    /// <see cref="WorkflowContext.IsSecret"/> is true for it. Leave out <paramref name="value"/> for a
    /// secret the task itself produces.
    /// </summary>
    public TaskHarness WithSecret(string name, string? value = null)
    {
        _redactor.MarkSecret(name);
        if (value is not null)
        {
            Variables[name] = value;
        }

        return this;
    }

    /// <summary>
    /// Whether a variable is a secret: given with <see cref="WithSecret"/>, or made one by a task the
    /// harness ran, through <see cref="WorkflowContext.SetSecret"/>.
    /// </summary>
    public bool IsSecret(string name) => _redactor.IsSecret(name);

    /// <summary>Sets a value as if given with <c>--set name=value</c>; it is also a variable.</summary>
    public TaskHarness WithOverride(string name, string value)
    {
        _overrides[name] = value;
        Variables[name] = value;
        return this;
    }

    /// <summary>Runs the step in <paramref name="directory"/>, e.g. a temporary folder the test made.</summary>
    public TaskHarness InDirectory(string directory)
    {
        WorkingDirectory = Path.GetFullPath(directory);
        return this;
    }

    /// <summary>
    /// A context like the one a workflow hands the task: inputs expanded, raw inputs as given,
    /// sharing <see cref="Variables"/>, <see cref="Logger"/> and <see cref="Processes"/>.
    /// </summary>
    /// <exception cref="LoomException">An input refers to a variable that isn't set.</exception>
    public StepContext CreateContext()
    {
        var redactor = _redactor;
        var workflow = new WorkflowContext
        {
            WorkingDirectory = WorkingDirectory,
            Logger = new RedactingLogger(Logger, redactor),
            VariableOverrides = new Dictionary<string, string>(_overrides, StringComparer.OrdinalIgnoreCase),
            Variables = Variables,
            Redactor = redactor,
            Processes = Processes,
        };

        return new StepContext
        {
            Workflow = workflow,
            DisplayName = DisplayName,
            Inputs = VariableExpander.ExpandAll(_inputs, Variables),
            RawInputs = new Dictionary<string, string>(_inputs, StringComparer.OrdinalIgnoreCase),
            ListInputs = VariableExpander.ExpandLists(_listInputs, Variables),
        };
    }

    /// <summary>Runs <paramref name="task"/> with a new context from <see cref="CreateContext"/>. What it throws comes through as it is, unredacted.</summary>
    public Task RunAsync(ITask task, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(task);
        return task.ExecuteAsync(CreateContext(), cancellationToken);
    }
}
