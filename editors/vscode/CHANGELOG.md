# Changelog

## 0.1.14

- Hover over a `$(name)` in a workflow, C# or JSON, to see which step sets it, with its task and target, or which
  parameter it is. Seeing the steps needs Loom 0.15.0.

## 0.1.13

- Completion and hover for Loom 0.13.0's new tasks, `commit-message` and `changelog-update`, and for
  `git-version`'s `paths`, `project` and `conventional` increment, from its schema.

## 0.1.12

- The Loom Targets view lists a workflow's git hooks (Loom 0.12.0), with a button to run one's targets:
  for `pre-commit`, those the staged files affect. A task can do the same with `"hook"`.
- Completion and hover for `hooks`, from Loom's schema.

## 0.1.11

- Completion and hover for Loom 0.11.0's new properties, from its schema: a target's `paths` and
  `project`, and a project's `affectsEverything`.

## 0.1.10

- Completion and hover for Loom 0.10.0's new properties, from its schema: a target's `confirm` and
  `matrix`, and a project's `include` and `groupOutput`.
- Editing one `*.loom.json` file refreshes the targets of every JSON project, since one can now
  `include` another.

## 0.1.9

- Completion and hover for Loom 0.9.0's new inputs and tasks, from its schema: a target's
  `exclusive`, `transform-config`'s `overlay` as a list with `optionalOverlays` and `keyPaths`,
  `acr-build` and `acr-clean-tags`.

## 0.1.8

- Completion and hover for Loom 0.8.0's new inputs and task, from its schema: `dotnet-test`'s
  `publishResults`, `publishCoverage`, `coverageReport` and `minimumCoverage`, `ci-build-tag`,
  and a project's new `ciSummary`.

## 0.1.7

- Completion and hover for Loom 0.7.0's new tasks, from its schema: `ci-build-number`,
  `azure-login`, `acr-login` and `azure-keyvault-secret`, and for a project's new
  `userSecretsId`.

## 0.1.6

- Completion and hover for Loom 0.6.0's new tasks, from its schema: `xml-peek`, `xml-poke`,
  `json-peek`, `json-poke`, `release-notes`, `http-request`, `git-version` and `github-release`.
- The extension's homepage is now https://loomrunner.com.

## 0.1.5

- Completion and hover for `docker-build`'s new `secrets` input, from Loom 0.5.0's schema.

## 0.1.4

- Completion for `exec`'s new `captureStderrAs` and `logOutput` inputs, from Loom 0.4.0's schema.

## 0.1.3

- Hover and completion for `*.loom.json` describe each task and its inputs, from Loom 0.3.0's schema.

## 0.1.2

- A failed step whose name uses variables (`Deploy to $(environment)`) is placed on its own line
  in the Problems panel, not on its target's.
- The Targets view no longer shows the full path next to a workflow at the top of the workspace.
- Screenshots on the Marketplace listing.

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
