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
- [ ] Unknown inputs are an error, in C# and JSON (done for `dotnet-build`, when its step runs).
- [ ] Real lists for values now comma-separated (docker tags and build args, test projects), and a real argument list for `exec`.
- [ ] Migrate built-in tasks, samples and README; add a migration note.

## 3. One engine

`Workflow` and `WorkflowRunner` duplicate retry, timeout, secret and logging logic.

- [ ] Extract one execution engine; build a `Workflow` from a `LoomProject`.
- [ ] Remove the duplicate logic, and share argument parsing between `RunArguments` and `CommandLineParser`.
- [ ] JSON gains targets, `dependsOn`, `continueOnError` and parallel steps.
- [ ] **Decision:** a condition syntax for JSON, or leave conditions C#-only?

## 4. Everyday build tasks

- [ ] `dotnet-restore`, `dotnet-pack`, `dotnet-publish`, `nuget-push`
- [ ] File globbing and path helpers; clean/copy/delete/zip tasks (replaces the inline `ArchiveTask`)
- [ ] `docker-push`
- [ ] Environment variables for `exec` and other process tasks

## 5. Workflow features

- [ ] Teardown steps that always run, including after failure or cancellation
- [ ] End-of-run summary: each target's status and duration
- [ ] `--list` and `--help` for C# workflows (currently "Unexpected argument"), with target descriptions
- [ ] Required parameters, validated before anything runs, optionally read from environment variables

## 6. CI

- [ ] GitHub Actions annotations and log grouping, behind one abstraction shared with Azure Pipelines
- [ ] CI for this repo, on Windows and Linux (some tests assume Windows, e.g. `powershell`)
- [ ] Versioning and package metadata (readme, repository URL, symbols); **decision:** where to publish

## 7. Incremental builds

- [ ] Declare inputs/outputs on a target and skip it when unchanged. Needs globbing from phase 4.

## Suggested first session

Commit the fixes, do phase 1, then settle the two phase 2 decisions and prototype the API on `dotnet-build` before migrating the rest.
