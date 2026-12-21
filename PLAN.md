# Loom plan

Written 2026-11-23, after the correctness fixes from the first review.

## Before starting

- [x] Commit the correctness fixes (on branch `correctness-fixes`). Include `local-packages/.gitkeep`: without it, restore fails on a fresh clone with an empty NuGet cache.
- [x] `global.json` pins SDK 10.0.100 with `rollForward: major`, so a machine with only SDK 11 still builds. The README pipeline example says 10.x to match.
- [x] Baseline: `dotnet test Loom.slnx` (221 tests) and `dotnet run workflow.loom.cs` should both pass.

## 1. Quick fixes

Small and independent.

- [x] Cancelling a JSON run exits 130 without a stack trace (currently 2), and a second Ctrl+C terminates. `src/Loom.Cli/Program.cs`
- [x] Optional delay/backoff between retries, in both runners (moves to one place after phase 3).
- [x] `transform-config`: stop overwriting the source by default, since switching environments twice leaves stale values. **Decided:** `output` is required.
- [x] `transform-config`: the doc comment claims ASP.NET Core layering, but the merge is case-sensitive and replaces arrays. **Decided:** keys match ignoring case; arrays are still replaced and the comment says so.
- [x] Secrets: redact each line of a multi-line value, and values a step sets at runtime (`WithSecret(name)`).
- [x] Unknown properties in `*.loom.json` are an error (unknown task inputs are phase 2).
- [x] `render-template`: an undefined variable is an error unless `allowUndefined` is true.

## 2. Typed task options

Mistyped input names currently compile and are silently ignored. Done before adding tasks, so new ones start on the right API.

- [x] **Decided:** options are properties on the task, e.g. `new DotNetBuildTask { Project = "..." }`; string inputs remain for JSON. `TaskOptions` resolves both, and setting one option both ways is an error. Prototyped on `dotnet-build`.
- [x] **Decided:** text options are `InputString`, expanded when the step runs. Flags are `bool?`; a variable-driven flag uses a string input.
- [x] Unknown inputs are an error, in C# and JSON, for every built-in task (checked when its step runs, before it does anything).
- [x] Real lists for values now comma-separated (docker tags and build args, test projects), and a real argument list for `exec`. **Decided:** in JSON a list is an array; a single string is a one-item list (no comma splitting), except `exec`'s `arguments`, which is still split like a shell.
- [x] Migrate built-in tasks, samples and README; add a migration note. `ForEach` gained an overload that creates a task per item. `samples/consumer` and `samples/plugin` keep string inputs, since they build against the 0.1.0 packages.

## 3. One engine

`Workflow` and `WorkflowRunner` duplicate retry, timeout, secret and logging logic.

- [x] Extract one execution engine; build a `Workflow` from a `LoomProject` (`Workflow.FromProject`).
- [x] Remove the duplicate logic (`WorkflowRunner` and the CLI's `CancellableRun` are gone), and share argument parsing: `loom run` uses `RunArguments`, plus its project file and `--plugins`. `--task` is replaced by `--step`.
- [x] JSON gains targets, `dependsOn`, `defaultTarget`, `continueOnError` and parallel steps.
- [x] **Decided:** JSON conditions are simple comparisons: `"when": { "variable": { "equals" | "notEquals": "value" } }`, all must hold, ignoring case.

## 4. Everyday build tasks

- [x] `dotnet-restore`, `dotnet-pack`, `dotnet-publish`, `nuget-push` (Loom expands `nuget-push` wildcards itself: `dotnet nuget push` doesn't on Windows).
- [x] File globbing and path helpers (`FileGlob`); `clean-directory`, `copy-files`, `delete-files` and `zip` tasks (replaced the inline `ArchiveTask`).
- [x] `docker-push`
- [x] Environment variables for `exec` and every other process task (`environmentVariables`, `KEY=VALUE` items); `ProcessRunOptions` and `ProcessRunner.RunCheckedAsync` for task authors.

## 5. Workflow features

- [x] Teardown steps that always run, including after failure or cancellation: `.Finally(...)` on a target and on the workflow; `"finally"` in JSON.
- [x] End-of-run summary: each target's status and duration
- [x] `--list` and `--help` for C# workflows, with target descriptions (`.Description(...)`, JSON `"description"`)
- [x] Required parameters, validated before anything runs, optionally read from environment variables: `.WithParameter(...)`, JSON `"parameters"`.

## 6. CI

- [x] GitHub Actions annotations and log grouping, behind one abstraction shared with Azure Pipelines (`CiSystem`, `--ci`)
- [x] CI for this repo, on Windows and Linux (`.github/workflows/ci.yml`, running `workflow.loom.cs`)
- [x] Versioning and package metadata (readme, repository URL, symbols). **Decided:** nuget.org on `v*` tags, as `LoomRunner.*` (`Loom.Core` is taken there).

## 7. Incremental builds

- [x] Declare inputs/outputs on a target and skip it when unchanged: `.Incremental(inputs, outputs, variables)`, JSON `"incremental"`, `--force`. Content hashes in `.loom/incremental.json`.

## 8. Running at scale

- [x] Label log lines with their target (and step, in a parallel target) when more than one could be running
- [x] Limit parallelism: `--max-parallel <n>`, `.MaxParallel(n)`, JSON `"maxParallel"`
- [x] Parameters required by a target, checked only when it is in the plan: `.Requires(...)`, JSON `"requires"`
- [x] Machine-readable run report: `--report <file>`
- [x] `loom --version`

## 9. Everyday tasks, round 2

- [x] `git-info` (commit, branch, tag, version from a `v*` tag), `git-tag`, `git-push`; the self-build's version comes from `git-info`
- [x] `docker-login`, with the password on stdin
- [x] `replace-in-file` and `unzip` (zip, tar, tar.gz)
- [x] `wait-for-http`
- [x] `exec`: standard input, accepted exit codes, capturing the exit code; `ProcessRunOptions.StandardInput` for task authors

## Suggested first session

Commit the fixes, do phase 1, then settle the two phase 2 decisions and prototype the API on `dotnet-build` before migrating the rest.
