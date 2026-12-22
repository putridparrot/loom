# Changelog

## 0.1.1

- Failed steps show in the Problems panel, on the line of the workflow file that defines them.
  Runs write a report (`--report`), which the extension reads when the run ends.
- A C# workflow's compile errors link to their line (`$msCompile`).

## 0.1.0

First preview.

- Validation and completion for `*.loom.json`, using Loom's JSON schema.
- The Loom Targets view in the Explorer, with run and dry run buttons.
- A VS Code task for each target, and `"type": "loom"` tasks in `tasks.json`.
- Commands: Run Target, Dry Run, Refresh Targets and Install the loom Tool.
- Finds `loom` on `PATH` or in `~/.dotnet/tools`, or offers to install `LoomRunner.Cli`.
