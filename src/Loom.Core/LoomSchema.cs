using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Loom.Core;

/// <summary>
/// A JSON schema (draft-07) for <c>*.loom.json</c> project files, generated from the registered
/// tasks so it can't drift from the code: each described task (see <see cref="TaskInputs"/>) gets
/// its inputs checked by name, kind and whether they're required. A task whose inputs can't be
/// described, such as a plugin that only reads string inputs, accepts any inputs.
/// </summary>
public static class LoomSchema
{
    public static JsonObject Generate(IEnumerable<ITask> tasks)
    {
        var ordered = tasks.OrderBy(task => task.Name, StringComparer.Ordinal).ToList();

        var definitions = new JsonObject
        {
            ["stringList"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
            [ValueDefinition(TaskInputKind.Text)] = Value(TaskInputKind.Text),
            [ValueDefinition(TaskInputKind.Flag)] = Value(TaskInputKind.Flag),
            [ValueDefinition(TaskInputKind.Number)] = Value(TaskInputKind.Number),
            [ValueDefinition(TaskInputKind.List)] = Value(TaskInputKind.List),
            [ValueDefinition(TaskInputKind.NumberList)] = Value(TaskInputKind.NumberList),
            ["conditions"] = Conditions(),
            ["parameter"] = Parameter(),
            ["hook"] = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["targets"] = new JsonObject
                    {
                        ["description"] = "The targets to run, if the hook's files affect them.",
                        ["type"] = "array",
                        ["items"] = new JsonObject { ["type"] = "string" },
                        ["minItems"] = 1,
                    },
                    ["restage"] = new JsonObject
                    {
                        ["description"] = "For pre-commit: add what the targets change in the staged files, such as a formatter's fixes, to the commit. Defaults to false.",
                        ["type"] = "boolean",
                    },
                },
                ["required"] = new JsonArray("targets"),
                ["additionalProperties"] = false,
            },
            ["incremental"] = Incremental(),
            ["target"] = Target(),
            ["steps"] = new JsonObject { ["type"] = "array", ["items"] = Ref("step") },
            ["step"] = Step(ordered),
        };

        foreach (var task in ordered)
        {
            if (TaskInputs.Describe(task) is { Count: > 0 } inputs)
            {
                definitions[InputsDefinition(task)] = Inputs(inputs);
            }
        }

        return new JsonObject
        {
            ["$schema"] = "http://json-schema.org/draft-07/schema#",
            ["title"] = "Loom project file (*.loom.json)",
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["$schema"] = new JsonObject { ["type"] = "string" },
                ["name"] = Described("string", "The project's name."),
                ["include"] = Described(Ref("stringList"), "Other files, relative to this one, whose variables, secrets, parameters and targets this project takes in. An included file can hold only include, variables, secrets, parameters and targets. This file's variables and parameters win over an included file's, and a later include's over an earlier one's; a target defined twice is an error."),
                ["hooks"] = new JsonObject
                {
                    ["description"] = "Git hooks and the targets each runs, once 'loom hooks install' has set them up. Only the targets the hook's files affect run.",
                    ["type"] = "object",
                    ["properties"] = new JsonObject(GitHooks.Names.Select(name => KeyValuePair.Create<string, JsonNode?>(name, Ref("hook")))),
                    ["additionalProperties"] = false,
                },
                ["affectsEverything"] = Described(Ref("stringList"), "Files that matter to every target, such as global.json or Directory.Build.props: with --affected-since or --affected-files, a change to one makes every target affected. This file and the ones it includes always count."),
                ["variables"] = new JsonObject
                {
                    ["description"] = "Default variable values; --set and --environment override them.",
                    ["type"] = "object",
                    ["additionalProperties"] = new JsonObject { ["type"] = "string" },
                },
                ["secrets"] = Described(Ref("stringList"), "Variables whose values are redacted wherever Loom logs."),
                ["parameters"] = new JsonObject
                {
                    ["description"] = "Values the run needs, keyed by name. A name can't also be a variable.",
                    ["type"] = "object",
                    ["additionalProperties"] = Ref("parameter"),
                },
                ["userSecretsId"] = Described("string", "Read values from the .NET user secrets with this id (dotnet user-secrets set <name> <value> --id <id>). --set and --variables win over them; they win over a parameter's environment variable and default, and are redacted wherever Loom logs."),
                ["steps"] = Described(Ref("steps"), "Steps outside any target, which form a target named \"default\"."),
                ["targets"] = new JsonObject
                {
                    ["description"] = "Named groups of steps.",
                    ["type"] = "object",
                    ["additionalProperties"] = Ref("target"),
                },
                ["finally"] = Described(Ref("steps"), "Steps that run after everything else, whatever happened."),
                ["defaultTarget"] = Described("string", "What runs without --target. Not needed when there's only one target."),
                ["continueOnError"] = Described("boolean", "Keep running what doesn't depend on a failure, and report every failure at the end. --fail-fast overrides it."),
                ["maxParallel"] = Described("integer", "At most this many steps at once. --max-parallel overrides it.", minimum: 1),
                ["exportToCi"] = Described(Ref("stringList"), "Variables to pass on to later steps of the CI pipeline at the end of the run."),
                ["ciSummary"] = Described("boolean", "Add a table of the run's targets, their results and times, to the CI run's summary page. Defaults to true; --no-ci-summary overrides it."),
                ["groupOutput"] = Described("boolean", "Print each target's log as one block when it finishes, so targets running at the same time don't interleave; in CI each block is a log group. Defaults to false; --group-output and --no-group-output override it."),
            },
            ["additionalProperties"] = false,
            ["anyOf"] = new JsonArray(Required("steps"), Required("targets"), Required("include"), Required("variables"), Required("parameters")),
            ["definitions"] = definitions,
        };
    }

    /// <summary>The schema as indented JSON with <c>\n</c> line endings, the same on every platform.</summary>
    public static string GenerateText(IEnumerable<ITask> tasks) =>
        Generate(tasks).ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }) + "\n";

    private static JsonObject Step(IReadOnlyList<ITask> tasks)
    {
        var step = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["task"] = new JsonObject
                {
                    ["description"] = "The name of a registered task: built in, or from a plugin.",
                    ["anyOf"] = new JsonArray(
                        new JsonObject
                        {
                            ["enum"] = new JsonArray(tasks.Select(task => (JsonNode)task.Name).ToArray()),
                            // Not part of JSON schema, but VS Code shows these beside each completion.
                            ["enumDescriptions"] = new JsonArray(tasks.Select(task => (JsonNode)(TaskInputs.DescriptionOf(task) ?? "")).ToArray()),
                        },
                        new JsonObject { ["type"] = "string" }),
                },
                ["displayName"] = Described("string", "A label shown in logs; $(name) is expanded. Defaults to the task name."),
                ["inputs"] = new JsonObject
                {
                    ["description"] = "The task's options. $(name) is expanded in every value.",
                    ["type"] = "object",
                    ["additionalProperties"] = new JsonObject { ["type"] = new JsonArray("string", "number", "boolean", "array") },
                },
                ["retries"] = Described("integer", "Extra attempts on top of the first if the step fails.", minimum: 0),
                ["retryDelaySeconds"] = Described("integer", "Seconds to wait before the first retry, doubling before each later one up to five minutes. Omit to retry immediately.",
                    minimum: 0, maximum: (int)RetryBackoff.MaxDelay.TotalSeconds),
                ["timeoutSeconds"] = Described("integer", "Max seconds per attempt. Omit for no timeout.", minimum: 1),
                ["when"] = Described(Ref("conditions"), "Run the step only when every condition holds."),
                ["continueOnError"] = Described("boolean", "A failure is logged as a warning and doesn't fail the target."),
            },
            ["required"] = new JsonArray("task"),
            ["additionalProperties"] = false,
        };

        var rules = new JsonArray();
        foreach (var task in tasks)
        {
            var inputs = TaskInputs.Describe(task);
            var description = TaskInputs.DescriptionOf(task);
            if (inputs.Count == 0 && description is null)
            {
                continue;
            }

            var properties = new JsonObject();
            if (description is not null)
            {
                // Shown when hovering over the task's name in a step.
                properties["task"] = new JsonObject { ["description"] = description };
            }

            if (inputs.Count > 0)
            {
                properties["inputs"] = Ref(InputsDefinition(task));
            }

            var then = new JsonObject { ["properties"] = properties };
            if (inputs.Any(input => input.Required))
            {
                then["required"] = new JsonArray("inputs");
            }

            rules.Add(new JsonObject
            {
                ["if"] = new JsonObject
                {
                    ["properties"] = new JsonObject { ["task"] = new JsonObject { ["const"] = task.Name } },
                    ["required"] = new JsonArray("task"),
                },
                ["then"] = then,
            });
        }

        if (rules.Count > 0)
        {
            step["allOf"] = rules;
        }

        return step;
    }

    private static JsonObject Inputs(IReadOnlyList<TaskInputDescriptor> inputs)
    {
        var properties = new JsonObject();
        foreach (var input in inputs)
        {
            var value = Ref(ValueDefinition(input.Kind));
            properties[input.Name] = input.Description is null ? value : Described(value, input.Description);
        }

        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };

        var required = inputs.Where(input => input.Required).Select(input => (JsonNode)input.Name).ToArray();
        if (required.Length > 0)
        {
            schema["required"] = new JsonArray(required);
        }

        schema["additionalProperties"] = false;
        return schema;
    }

    // What the loader accepts for each kind: a scalar is read as text, and a flag or a number may
    // also be a string such as "$(name)", resolved when the step runs.
    private static JsonObject Value(TaskInputKind kind) => kind switch
    {
        TaskInputKind.Text => new JsonObject { ["description"] = "$(name) is expanded when the step runs.", ["type"] = new JsonArray("string", "number", "boolean") },
        TaskInputKind.Flag => new JsonObject { ["description"] = "true or false.", ["type"] = new JsonArray("boolean", "string") },
        TaskInputKind.Number => new JsonObject { ["description"] = "A whole number.", ["type"] = new JsonArray("integer", "string") },
        TaskInputKind.List => new JsonObject
        {
            ["description"] = "A list; a single string is a one-item list.",
            ["type"] = new JsonArray("array", "string", "number", "boolean"),
            ["items"] = new JsonObject { ["type"] = new JsonArray("string", "number", "boolean") },
        },
        TaskInputKind.NumberList => new JsonObject
        {
            ["description"] = "A list of whole numbers.",
            ["type"] = new JsonArray("array", "integer", "string"),
            ["items"] = new JsonObject { ["type"] = new JsonArray("integer", "string") },
        },
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static JsonObject Conditions() => new()
    {
        ["description"] = "Keyed by variable name; every entry must hold. Values are compared ignoring case.",
        ["type"] = "object",
        ["additionalProperties"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["equals"] = Described("string", "The variable must have this value."),
                ["notEquals"] = Described("string", "The variable must not have this value."),
            },
            ["additionalProperties"] = false,
            ["oneOf"] = new JsonArray(Required("equals"), Required("notEquals")),
        },
    };

    private static JsonObject Parameter() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["description"] = Described("string", "Shown by --list, and when the parameter is missing."),
            ["fromEnvironment"] = Described("string", "An environment variable to read the value from when --set doesn't give one."),
            ["secret"] = Described("boolean", "Redact the value wherever Loom logs."),
            ["default"] = Described("string", "The value when it isn't set any other way. Omit to make the parameter required."),
        },
        ["additionalProperties"] = false,
    };

    private static JsonObject Incremental() => new()
    {
        ["description"] = "Skip the target when its inputs, outputs, variables and steps are unchanged since its last successful run.",
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["inputs"] = Described(Ref("stringList"), "File patterns relative to the working directory; a leading ! excludes."),
            ["outputs"] = Described(Ref("stringList"), "File patterns for what the target produces."),
            ["variables"] = Described(Ref("stringList"), "Variables whose values matter."),
        },
        ["required"] = new JsonArray("inputs", "outputs"),
        ["additionalProperties"] = false,
    };

    private static JsonObject Target() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["description"] = Described("string", "A one-line summary shown by --list."),
            ["dependsOn"] = Described(Ref("stringList"), "Targets that run first, each at most once per run."),
            ["parallel"] = Described("boolean", "Run this target's steps concurrently instead of in order."),
            ["when"] = Described(Ref("conditions"), "Only run the target when every condition holds."),
            ["requires"] = Described(Ref("stringList"), "Parameters this target needs, so they're required only when it runs."),
            ["exclusive"] = Described(Ref("stringList"), "Shared resources this target needs to itself, such as an output folder or a test database: targets that name the same one never run at the same time."),
            ["paths"] = Described(Ref("stringList"), "The files this target is about, relative to the working directory; a leading ! excludes. With --affected-since or --affected-files the target runs only if one of them, or a target it depends on, changed. Defaults to incremental's inputs, unless the target has a project, or else to the folder of the included file that defines the target, when that's a subfolder. With none of these, Loom can't tell, so it runs."),
            ["project"] = Described("string", "The .NET project file this target is about, relative to the working directory: with --affected-since or --affected-files, a change in its folder, or in that of a project it references, affects the target. With paths as well, either counts."),
            ["confirm"] = new JsonObject
            {
                ["description"] = "Ask before running the target: true, or the question to show, e.g. \"Deploy $(version) to production?\". Where nobody can answer, as in CI, the run fails unless given --yes.",
                ["type"] = new JsonArray("boolean", "string"),
            },
            ["matrix"] = new JsonObject
            {
                ["description"] = "Make this a matrix: one target for every combination of these axes' values, named after this one and the values (test-net8.0-linux), and this target depending on them all. $(matrix.axis) in the target is each combination's value.",
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["exclude"] = new JsonObject
                    {
                        ["description"] = "Combinations to leave out: each entry leaves out every combination with all of its values, e.g. { \"os\": \"windows\", \"framework\": \"net8.0\" }.",
                        ["type"] = "array",
                        ["items"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = new JsonObject { ["type"] = "string" } },
                    },
                },
                ["additionalProperties"] = new JsonObject
                {
                    ["description"] = "An axis: its values, each used in a target's name.",
                    ["type"] = "array",
                    ["items"] = new JsonObject { ["type"] = "string" },
                    ["minItems"] = 1,
                },
                ["minProperties"] = 1,
            },
            ["incremental"] = Ref("incremental"),
            ["steps"] = Ref("steps"),
            ["finally"] = Described(Ref("steps"), "Steps that run after the target's steps whatever happened, once one of them has started."),
        },
        ["additionalProperties"] = false,
    };

    private static string InputsDefinition(ITask task) => $"inputs-{task.Name}";

    private static string ValueDefinition(TaskInputKind kind) => kind switch
    {
        TaskInputKind.Text => "text",
        TaskInputKind.Flag => "flag",
        TaskInputKind.Number => "number",
        TaskInputKind.List => "list",
        TaskInputKind.NumberList => "numberList",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static JsonObject Ref(string definition) => new() { ["$ref"] = $"#/definitions/{definition}" };

    private static JsonObject Required(string property) => new() { ["required"] = new JsonArray(property) };

    private static JsonObject Described(string type, string description, int? minimum = null, int? maximum = null)
    {
        var schema = new JsonObject { ["description"] = description, ["type"] = type };
        if (minimum is not null)
        {
            schema["minimum"] = minimum;
        }

        if (maximum is not null)
        {
            schema["maximum"] = maximum;
        }

        return schema;
    }

    // draft-07 ignores keywords beside $ref, so a description goes in an allOf around it.
    private static JsonObject Described(JsonObject reference, string description) =>
        new() { ["description"] = description, ["allOf"] = new JsonArray(reference) };
}
