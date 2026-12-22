# Loom Runner for VS Code

Edit, validate and run [Loom](https://github.com/putridparrot/loom) workflows: C# workflows
(`workflow.loom.cs`) and JSON projects (`*.loom.json`).

## Features

- **Validation and completion for `*.loom.json`**: task names, each task's inputs (which ones are
  required, and what type they take), targets, parameters and conditions, from Loom's JSON schema.
  Plugin tasks are allowed too, without input checks.
- **Loom Targets view** in the Explorer: every workflow in the workspace with its targets, the
  default one starred. Hover over a target to see its description, dependencies and the parameters
  it needs. Run or dry-run a target with the buttons next to it.
- **Tasks**: each target is a VS Code task (Terminal > Run Task > loom). The default target is in
  the Build group. You can also write a Loom task in `tasks.json`:

  ```json
  { "type": "loom", "file": "workflow.loom.cs", "target": "test", "label": "Loom: test" }
  ```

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
- The list refreshes when a workflow file changes. If a C# workflow's targets come from other
  files, use **Refresh Targets**.
