# Loom Runner for VS Code

Edit, validate and run [Loom](https://github.com/putridparrot/loom) workflows: C# workflows
(`workflow.loom.cs`) and JSON projects (`*.loom.json`).

## Features

### Loom Targets view

Every workflow in the workspace, with its targets, in the Explorer. The default target is
starred. Hover over a target to see its description, dependencies and the parameters it needs,
and run or dry-run it with the buttons next to it.

![The Loom Targets view in the Explorer, listing the targets of a JSON project and a C# workflow](https://raw.githubusercontent.com/putridparrot/loom/main/editors/vscode/media/targets.png)

A workflow's git hooks are listed after its targets (from Loom 0.12.0). Run `pre-commit` with the button
next to it to check what you've staged, without committing. To have git run them, use
`loom hooks install`.

### Completion and validation for `*.loom.json`

Task names, each task's inputs (which ones are required, and what type they take), targets,
parameters and conditions, from Loom's JSON schema. Plugin tasks are allowed too, without input
checks.

![Completion of task names in a Loom JSON project](https://raw.githubusercontent.com/putridparrot/loom/main/editors/vscode/media/completion.png)

![A misspelled task input underlined, with the schema's message in the hover](https://raw.githubusercontent.com/putridparrot/loom/main/editors/vscode/media/validation.png)

### Where a variable comes from

Hover over a `$(name)` in a C# workflow or a JSON project to see the steps that set it, such as "Set by
`Version` (`git-version`) in target `pack`", or the parameter it is, with its description and default.

Seeing the steps needs Loom 0.15.0 or later: the `loom` tool for a JSON project, or the `#:package` lines in a C# workflow.
There's no hover for a variable that only the workflow declares, or that an inline C# step sets, since Loom can't tell.

### Failed steps in the Problems panel

When a run fails, each failed step is listed as an error on the line of the workflow file that
defines it (or its target, for a step named at runtime, such as one from `ForEach`). A C#
workflow's compile errors link to their line too. The run itself is an ordinary terminal, so its
output and Ctrl+C work as usual.

![A failed step shown in the Problems panel and underlined in the project file](https://raw.githubusercontent.com/putridparrot/loom/main/editors/vscode/media/problems.png)

### Tasks and commands

- **Tasks**: each target is a VS Code task (Terminal > Run Task > loom). The default target is in
  the Build group. You can also write a Loom task in `tasks.json`:

  ```json
  { "type": "loom", "file": "workflow.loom.cs", "target": "test", "label": "Loom: test" }
  ```

  With `"hook": "pre-commit"` instead of a target, it runs that git hook's targets.
  Add `"dryRun": true` to see what would run without running it.
- **Commands**: `Loom: Run Target...`, `Loom: Dry Run...`, `Loom: Refresh Targets` and
  `Loom: Install the loom Tool`.

## Requirements

- The [.NET SDK](https://dotnet.microsoft.com/download) (10 or later). C# workflows run with
  `dotnet run workflow.loom.cs` and need nothing else.
- JSON projects run with the `loom` tool. If it isn't installed, the extension offers to install it
  (`dotnet tool install -g LoomRunner.Cli`).

## Settings

| Setting     | Description                                                                                                   |
| ----------- | ------------------------------------------------------------------------------------------------------------- |
| `loom.path` | The `loom` tool to use for JSON projects. Empty (the default) uses `loom` from `PATH`, then `~/.dotnet/tools`. |

## Notes

- Targets are listed with `--list --json`. For a C# workflow that means building it, so the first
  listing can take a few seconds.
- The first hover over a variable reads the workflow's plan with `--dry-run --json`, which runs none of its steps.
  It's for the file as last saved.
- The list refreshes when a workflow file changes. If a C# workflow's targets come from other
  files, use **Refresh Targets**.
