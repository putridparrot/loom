# Loom

Loom is a small, pluggable task runner for .NET projects — the same idea as Cake, Nant,
or Fake, built around a single interface (`ITask`) so new capabilities can be added
without touching the runner itself.

The primary way to define a workflow is **plain C#**: a `*.loom.cs` file, run directly
with `dotnet run` using .NET 10's file-based apps feature — no project file of its own,
no compile step to manage. It's a fluent pipeline of named steps, where each step is
either one of Loom's built-in tasks, an ad-hoc lambda using any .NET/C# library you like
(`File.Copy`, `Directory`, HTTP calls, whatever), or a one-off `ITask` class defined
right there in the same file. A declarative `*.loom.json` format is also supported for
teams that prefer a plain-data pipeline description; both share the same `ITask`
abstraction and built-in tasks underneath.

Website: [loomrunner.com](https://loomrunner.com)

Built-in tasks cover the workflow this was built for: switching `appsettings`/
`local.settings.json` between environments (a JSON overlay-merge), rendering arbitrary
text config from a template (Scriban) when the change is more than a few key overrides,
restoring/building/testing/packing/publishing .NET projects and pushing NuGet packages,
copying/deleting/zipping files by glob pattern, cloning/checking out git repos, and building
and pushing Docker images. For anything without a dedicated task yet (helm, kubectl, az, a deploy script),
`exec` runs it directly as a plain external command — the same escape hatch an inline step
is, just for a whole external program instead of C#. Tasks are grouped by domain into their
own project — `Loom.Tasks.DotNet`, `Loom.Tasks.Git`, `Loom.Tasks.GitHub`, `Loom.Tasks.Azure` — rather than piled into one, so "every
git task" (or every .NET task, or every domain you add later) lives in exactly one place.

Beyond running steps, Loom handles the things a real CI pipeline needs: independent
targets run concurrently on their own; a flaky step can retry; secret values are redacted
from logs; in Azure Pipelines and GitHub Actions each step's log is a collapsible group and
failures show up as annotations; `--dry-run` shows the plan without executing it; and Loom
ships as ordinary NuGet packages (`LoomRunner.Core`, `LoomRunner.Tasks`, ..., with
`LoomRunner.Cli` a `dotnet tool`), so other repos can depend on Loom without checking out
its source.

For VS Code there's the **[Loom Runner](https://marketplace.visualstudio.com/items?itemName=putridparrot.loomrunner)**
extension (a pre-release for now): validation and completion for `*.loom.json`, a Targets view
in the Explorer, and a VS Code task for each target. Its source is in `editors/vscode/`.

## Packages

Loom is published on nuget.org as nine packages. Their IDs start with `LoomRunner.` because
`Loom.Core` was already taken; the namespaces are still `Loom.Core`, `Loom.Tasks` and so on.
Which ones you need depends on how you write your workflows.

| Package | What it's for | You need it when |
| --- | --- | --- |
| `LoomRunner.Core` | The engine: the `Workflow` builder, targets and steps, variables, parameters and secrets, CI logging, and `ITask` for writing your own tasks. | You write a workflow in C#, or a plugin task. Each task package below brings it in too. |
| `LoomRunner.Tasks` | General-purpose tasks: `exec` for any program, files (`copy-files`, `delete-files`, `clean-directory`, `zip`, `unzip`, `replace-in-file`, `download-file`), config (`transform-config`, `render-template`, `xml-peek`, `xml-poke`, `json-peek`, `json-poke`), `release-notes` (from a changelog), `ci-build-number`, `ci-build-tag`, Docker (`docker-build`, `docker-login`, `docker-push`, `docker-compose-up`, `docker-compose-down`), `wait-for-http` and `http-request`. | Almost every C# workflow: `exec` alone covers any tool without a task of its own. |
| `LoomRunner.Tasks.DotNet` | Building and shipping .NET code: `dotnet-restore`, `dotnet-build`, `dotnet-test`, `dotnet-format`, `dotnet-pack`, `dotnet-publish`, `dotnet-tool-restore` and `nuget-push`. | A C# workflow builds, tests or publishes .NET projects. |
| `LoomRunner.Tasks.Git` | Git: `git-info` (commit, branch, tag and version as variables), `git-version` (a version for any commit, from the nearest tag), `git-clone`, `git-checkout`, `git-tag`, `git-push`, `commit-message` (checks for conventional commits) and `changelog-update` (writes the changelog from them). | A C# workflow versions from tags, tags a release, checks commit messages, or works with another repository. |
| `LoomRunner.Tasks.GitHub` | GitHub: `github-release` (creates a release for a tag and uploads its assets). | A C# workflow publishes a GitHub release. |
| `LoomRunner.Tasks.Azure` | Azure, through the Azure CLI: `azure-login` (signs in as a service principal) `acr-login` (logs Docker in to Azure Container Registry with a short-lived token), `acr-build` (builds and pushes an image in ACR, with no Docker on the agent), `acr-clean-tags` (deletes old tags) and `azure-keyvault-secret` (reads a Key Vault secret into a redacted variable). | A workflow builds or pushes images in ACR, reads secrets from Key Vault, or runs `az` as a build service principal. |
| `LoomRunner.Cli` | The `loom` command, a .NET tool: runs C# workflows and `*.loom.json` projects (`loom run`), installs git hooks (`loom hooks`), shows the tasks and their inputs (`loom tasks`) and writes the JSON schema (`loom schema`). Every task above is built in. | You write workflows as JSON, use git hooks, or want a shorter command than `dotnet run`. |
| `LoomRunner.Templates` | `dotnet new loom`, which writes a starter `workflow.loom.cs` with build, test and pack targets. | You're starting a new C# workflow. |
| `LoomRunner.Testing` | Helpers for testing a task: `TaskHarness` gives it a `StepContext` with inputs, variables and secrets, records what it logs, and fakes the programs it runs. Works with any test framework. | You write a plugin task, or your own `ITask`, and want unit tests for it. |

How you get them:

```csharp
// A C# workflow references the task packages it uses, with "#:package" at the top of the file:
#:package LoomRunner.Core@0.14.0
#:package LoomRunner.Tasks.DotNet@0.14.0
```

```sh
dotnet tool install -g LoomRunner.Cli      # the loom command, for *.loom.json projects
dotnet new install LoomRunner.Templates    # then "dotnet new loom" to start a workflow
```

A plugin task is a class library that references `LoomRunner.Core` alone (see
[Plugins](#plugins-adding-a-task-without-looms-source)); its test project adds
`LoomRunner.Testing`, at the same version as `LoomRunner.Core`.

## Layout

```text
Loom.slnx
nuget.config          points restores (including #:package in a *.loom.cs) at local-packages/ + nuget.org
.github/workflows/ci.yml   CI: runs workflow.loom.cs to test on Windows and Linux, pack, and publish tags
src/
  Loom.Core/   ITask, WorkflowContext/StepContext, the fluent Workflow builder, variable
               expansion, secrets redaction, CI logging (Azure Pipelines, GitHub Actions), the plugin loader, plus
               the JSON project-file model (LoomProject, run with Workflow.FromProject)
  Loom.Tasks/         transform-config, render-template (Scriban), docker-build, docker-login, docker-push,
                      docker-compose-up, docker-compose-down, exec, wait-for-http, http-request, download-file,
                      copy-files, delete-files, clean-directory, zip, unzip, replace-in-file,
                      xml-peek, xml-poke, json-peek, json-poke, release-notes, ci-build-number,
                      ci-build-tag
  Loom.Tasks.DotNet/  dotnet-restore, dotnet-build, dotnet-test, dotnet-format, dotnet-tool-restore,
                      dotnet-pack, dotnet-publish, nuget-push
  Loom.Tasks.Git/     git-clone, git-checkout, git-info, git-version, git-tag, git-push, commit-message, changelog-update
  Loom.Tasks.GitHub/  github-release
  Loom.Tasks.Azure/   azure-login, acr-login, acr-build, acr-clean-tags,
                      azure-keyvault-secret
  Loom.Cli/    the "loom" console app for the JSON project-file format (packs as a dotnet tool)
  Loom.Testing/   TaskHarness, RecordingLogger and FakeProcessRunner for testing tasks (packs as LoomRunner.Testing)
templates/
  Loom.Templates/   the "dotnet new loom" template (packs as LoomRunner.Templates)
tests/
  Loom.Core.Tests/
  Loom.Cli.Tests/
  Loom.Tasks.Tests/
  Loom.Tasks.DotNet.Tests/
  Loom.Tasks.Git.Tests/
  Loom.Tasks.GitHub.Tests/
  Loom.Tasks.Azure.Tests/
  Loom.Testing.Tests/   also runs the sample plugin's tests against this repo's source
samples/         appsettings files, a Scriban template, a demo Dockerfile, and a scaffolded
                 Helm chart, all used by workflow.loom.cs
samples/consumer/   a separate mini-workflow using #:package instead of #:project, proving
                    Loom works when consumed like any other NuGet-packaged dependency
samples/plugin/   a real plugin task (LoomSamplePlugin.csproj, references only the LoomRunner.Core
                  package) plus a demo.loom.json that runs it via loom's default plugin folder
samples/plugin-tests/   the plugin's tests, using the LoomRunner.Testing package
samples/website/   the whole-file examples on the website; a test checks that it shows the same text
samples/azure-devops/   an Azure DevOps pipeline (azure-pipelines.yml) and its workflow: version, build,
                        test, then an image pushed to Azure Container Registry as a service principal
local-packages/   packed .nupkg output for the samples (contents gitignored; recreated by `dotnet pack`)
artifacts/packages/   what the "pack" target makes, and "publish" pushes (gitignored)
workflow.loom.cs   example workflow (also used to build/test/package Loom itself)
site/              the project website, published to GitHub Pages by .github/workflows/pages.yml
```

## Building and running

```sh
dotnet build Loom.slnx
dotnet run workflow.loom.cs -- --environment staging
```

## The C# workflow (`*.loom.cs`)

`workflow.loom.cs` at the repo root is a real, runnable example — it transforms sample
config, copies a file, zips a directory using a task it defines locally, then builds and
tests Loom's own solution, grouped into named **targets** so each part can run on its own
or as a batch:

```csharp
#:project src/Loom.Core/Loom.Core.csproj
#:project src/Loom.Tasks/Loom.Tasks.csproj
#:project src/Loom.Tasks.DotNet/Loom.Tasks.DotNet.csproj

using Loom.Core;
using Loom.Tasks;
using Loom.Tasks.DotNet;

return await new Workflow("MyApp")
    .WithVariable("environment", "dev")
    .Target("transform", t => t.Step("Switch appsettings to $(environment)", new TransformConfigTask
    {
        Source = "src/MyApp/appsettings.json",
        Overlays = ["src/MyApp/appsettings.$(environment).json"],
        Output = "dist/appsettings.json",
    }))
    .Target("build", t => t.Step("Build", new DotNetBuildTask { Project = "src/MyApp/MyApp.csproj" }))
    .Target("test", t => t
        .DependsOn("build")
        .Step("Test", new DotNetTestTask { Projects = ["tests/MyApp.Tests/MyApp.Tests.csproj"] }))
    .Target("all", t => t.DependsOn("transform", "test"))
    .DefaultTarget("all")
    .RunAsync(args);
```

Run it like any file-based app:

```sh
dotnet run workflow.loom.cs -- --environment staging --set region=eu-west-1 --verbose
dotnet run workflow.loom.cs -- --target transform
dotnet run workflow.loom.cs -- --target build
```

That needs nothing but the .NET SDK, which makes it the simplest choice in CI. With the `loom` tool
installed (`dotnet tool install -g LoomRunner.Cli`), this does the same, without the `--`:

```sh
loom run workflow.loom.cs --environment staging --set region=eu-west-1 --verbose
loom workflow.loom.cs --target build      # "run" is optional
```

- `loom` starts the workflow with `dotnet run`, in the current directory, and exits with its exit
  code. The workflow uses the Loom version it references, whichever version `loom` is.
- The file comes before the options.
- Don't leave the `--` out of the `dotnet` command. `dotnet` has an `--environment` option too, so
  `dotnet run workflow.loom.cs --environment staging` takes it, says nothing, and runs the workflow
  for the default environment.

The examples below use `dotnet run`.

- `#:project` pulls in as many task projects (or your own libraries) as a workflow needs,
  without a `.csproj` of its own — `dotnet-build`/`dotnet-test` come from `Loom.Tasks.DotNet`,
  `git-clone`/`git-checkout` from `Loom.Tasks.Git`, the rest from `Loom.Tasks` itself; add
  a line only for the ones a given workflow actually uses.
- `.WithVariable(key, value)` sets a default; `--environment` / `--set key=value` on the
  command line override it, and `--environment staging` also reads `loom.staging.json` if
  it's there ([Settings per environment](#settings-per-environment-loomenvironmentjson)).
  Any step's display name or task option can reference a
  variable with `$(name)`; it's expanded when the step runs, so it sees values set by
  earlier steps.
- A task's options are properties (`new DotNetBuildTask { Project = "..." }`), so a
  misspelled one doesn't compile. See [Task options](#task-options) for the string inputs
  the JSON format uses.
- `.Target(name, configure)` groups one or more steps so they can be run together with
  `--target <name>`. A target can `.DependsOn(...)` other targets — they run first, each
  at most once even if several targets share the same dependency (`test` and `package`
  both depending on `build` in `workflow.loom.cs` builds only once). A target with no
  steps of its own, just dependencies (like `all` above), is a plain batch of the others.
- Workflows with no `.Target(...)` calls at all can just chain `.Step(...)` directly on
  `Workflow`, as before — it's sugar for a single implicit `"default"` target.
- `.DefaultTarget(name)` picks what runs when `--target` is omitted. Without it, a
  workflow with exactly one target runs that one automatically; with more than one and no
  default set, `--target` becomes required (and the error message lists what's available).
- `--step <name>` filters further, to steps within whichever target(s) got resolved, by
  display name or underlying task name — useful for running just one step locally.
- Exit code is `0` on success, `1` if every failure was a recognized `LoomException`
  (bad arguments, an unknown target, a dependency cycle, a task failure), `2` if anything
  unexpected failed (its stack trace is logged), `130` if the run was cancelled (Ctrl+C, or
  a [target that asks first](#targets-that-ask-first-requireconfirmation) wasn't confirmed) —
  safe to use directly as a CI gate.

### Parallelism

Targets are scheduled from the dependency graph you already declare with `.DependsOn(...)` —
no separate syntax needed. Targets with no dependency relationship between them run
concurrently, including ones whose steps are synchronous; a target starts as soon as its own
dependencies finish, without waiting for unrelated ones. (`--dry-run` groups targets into
"waves" to make the plan readable, but a real run doesn't pause between waves.) In `workflow.loom.cs`, `transform` and `build` have
no dependency on each other, so they run at the same time; `test` and `package` both only
depend on `build`, so once `build` finishes they *also* run concurrently with each other.

Steps *within* one target still run in declared order by default — unlike targets, Loom
has no way to know whether one step's output feeds the next, so it doesn't guess. Opt in
with `.Parallel()` when a target's own steps are genuinely independent:

```csharp
.Target("lint", t => t
    .Parallel()
    .Step("Lint C#", new ExecTask { Command = "dotnet", Arguments = ["format", "--verify-no-changes"] })
    .Step("Lint Helm chart", new ExecTask { Command = "helm", Arguments = ["lint", "samples/chart"] }))
```

**Telling concurrent output apart.** When two targets could run at the same time, every log
line from a step, including what its task and child processes print, starts with the target:
`[build] ==> Build Loom.slnx`. In a `.Parallel()` target the step is named too:
`[test/Test Loom.Core.Tests] ...`. A run where only one thing happens at a time has no labels.

**Limiting it.** Everything that's ready starts at once. `--max-parallel <n>` (or
`.MaxParallel(n)` in the workflow, `"maxParallel"` in JSON) caps how many steps run at the
same time, across all targets; `--max-parallel 1` runs one step at a time, which helps when
reading a log or debugging. A step waiting for a slot hasn't started: it doesn't count in its
duration, and a failure elsewhere (in fail-fast mode) stops it from starting.

**Targets that mustn't overlap: `.Exclusive(...)`.** Some targets don't depend on each other
but can't run at the same time: two test suites that share a database, two targets writing the
same output folder, two servers wanting the same port. Name the resource each one needs to
itself, and Loom runs them one after the other, in whatever order they're ready, while
everything else still runs alongside:

```csharp
.Target("api-tests", t => t.Exclusive("database").Step(...))
.Target("worker-tests", t => t.Exclusive("database").Step(...))
.Target("docs", t => t.Step(...))   // runs alongside either
```

In JSON it's `"exclusive": ["database"]` on the target. That's better than a `.DependsOn(...)`
that isn't really there, which fixes an order, or `--max-parallel 1`, which slows everything.
- A target takes its resources once its dependencies have finished, and keeps them until its
  finally steps have run.
- A target can name several resources, in any order, without risk of deadlock.
- Names ignore case.
- Waiting doesn't count in a target's time and holds no `--max-parallel` slot. The log says
  `Target 'worker-tests' is waiting for 'database', which 'api-tests' is using.`
- In fail-fast mode, a failure stops a waiting target from starting.
- `--list` shows `[exclusive: database]`, and `--dry-run` says which targets in a wave take
  turns.

**One block per target: `--group-output`.** When targets run at the same time their lines
interleave, each labelled `[target]`. `--group-output` holds each target's lines while it runs and
prints them together when it finishes, in the order they were logged, with any failure at the
end of its block:

```text
[api-tests] ==> Run API tests
[api-tests] Passed!  - Failed: 0, Passed: 120
[docs] ==> Build docs
[docs] Wrote 42 pages
```

- In Azure Pipelines and GitHub Actions each block is a collapsible log group named after the
  target, instead of a group per step, which CI can't show for steps running side by side.
- Lines are only held when two targets could run at once. A run whose targets go one at a time
  streams as usual, so a long build still shows its progress.
- The trade-off is that you see a target's lines when it finishes, not as they happen; the
  timestamp on each is when it was printed. Lines a step writes straight to the console, rather
  than through the log, aren't held.
- `.GroupOutput()` in C#, or `"groupOutput": true` at the top of a JSON project, makes it the
  default; `--no-group-output` turns it off for one run.

### Running a step over a collection: `.ForEach(...)`

`.ForEach(items, displayName, task)` adds one step per item instead of one step
that loops internally - each generated step is a first-class step: it shows up on its own
in `--dry-run`, can be targeted individually with `--step`, gets its own retry count, and
(combined with `.Parallel()`) runs concurrently with its siblings. `workflow.loom.cs`'s
`test` target uses it to run `dotnet-test` once per project, creating a task per item so
each can set its own options:

```csharp
.Target("test", t => t
    .DependsOn("build")
    .Parallel()
    .ForEach(
        [
            "tests/Loom.Core.Tests/Loom.Core.Tests.csproj",
            "tests/Loom.Cli.Tests/Loom.Cli.Tests.csproj",
            "tests/Loom.Tasks.Tests/Loom.Tasks.Tests.csproj",
            "tests/Loom.Tasks.DotNet.Tests/Loom.Tasks.DotNet.Tests.csproj",
            "tests/Loom.Tasks.Git.Tests/Loom.Tasks.Git.Tests.csproj",
        ],
        project => $"Test {Path.GetFileNameWithoutExtension(project)}",
        project => new DotNetTestTask { Projects = [project], Configuration = "Release", NoBuild = true }))   // "build" already built it
```

```text
$ dotnet run workflow.loom.cs -- --target test --dry-run
Wave 1:
  [build] Capture .NET SDK version
      sets dotnet_sdk_version
  [build] Build Loom.slnx (SDK $(dotnet_sdk_version))

Wave 2:
  [test] (steps run in parallel) Test Loom.Core.Tests
  [test] (steps run in parallel) Test Loom.Cli.Tests
  [test] (steps run in parallel) Test Loom.Tasks.Tests
  [test] (steps run in parallel) Test Loom.Tasks.DotNet.Tests
  [test] (steps run in parallel) Test Loom.Tasks.Git.Tests

$ dotnet run workflow.loom.cs -- --target test --step "Test Loom.Tasks.Tests"   # just one project
```

There are also `ForEach` overloads that share one task and set per-item string inputs
(`(item, s) => s.Input(...)`), and for inline C# instead of an `ITask` (matching `.Step`'s
`Action<StepContext>`/`Func<StepContext, CancellationToken, Task>` shapes). `dotnet-test`
itself also takes several projects, for the simple case where you don't need per-project
retries, filtering, or parallelism - just "run these together":

```csharp
.Step("Run all tests", new DotNetTestTask { Projects = ["tests/A.csproj", "tests/B.csproj"] })
```

### Matrix targets: `.Matrix(...)`

`.ForEach(...)` makes steps. `.Matrix(...)` makes targets: one for every combination of some
axes' values, such as each framework on each configuration. It also adds a target, named after
the matrix, that depends on them all:

```csharp
.Matrix("test",
    m => m.Axis("framework", "net8.0", "net10.0")
          .Axis("configuration", "Debug", "Release")
          .Exclude(cell => cell["framework"] == "net8.0" && cell["configuration"] == "Debug"),
    (t, cell) => t
        .DependsOn("build")
        .Step($"Test {cell["framework"]} {cell["configuration"]}", new DotNetTestTask
        {
            Projects = ["tests/App.Tests/App.Tests.csproj"],
            Framework = cell["framework"],
            Configuration = cell["configuration"],
        }))
```

```text
$ dotnet run workflow.loom.cs -- --list
Targets:
  build
  test-net8.0-Release   test with framework=net8.0, configuration=Release [depends on: build]
  test-net10.0-Debug    test with framework=net10.0, configuration=Debug [depends on: build]
  test-net10.0-Release  test with framework=net10.0, configuration=Release [depends on: build]
  test                  Every combination of test (3) [depends on: test-net8.0-Release, test-net10.0-Debug, test-net10.0-Release]
```

- Each combination's target is named after the matrix and its values, in axis order:
  `test-net10.0-Debug`. Run one on its own with `--target test-net10.0-Debug`, or all of them
  with `--target test`. Other targets can depend on either.
- The combinations don't depend on each other, so they run at the same time, within
  `--max-parallel`. Add `--group-output` to keep each one's output together.
- `cell["axis"]` gives a combination's value, ignoring the axis name's case. `configure` is
  called once for each combination, so the combination's target can be set up however you
  like: `.DependsOn(...)`, `.When(...)`, `.Exclusive(...)` and so on. A combination is
  described by its values unless `configure` gives it a `.Description(...)`.
- `.Exclude(cell => ...)` leaves out every combination it returns true for. A matrix that
  excludes everything is an error.
- Axis names are letters, digits, `_` and `-`. Values go into target names, so they can't be
  empty or hold spaces.

In a JSON project, give a target a `matrix`, and use `$(matrix.axis)` for a combination's
value (see [Targets](#targets)).

### Conditional targets: `.When(...)`

`.When(condition)` on a target only runs it when `condition` (given the resolved workflow
variables) returns true — the equivalent of an Azure Pipelines job `condition:`. It's
evaluated once, right before the target would otherwise run. A skipped target is *not* a
failure: anything depending on it still runs normally, same as a job condition evaluating
to false doesn't fail a pipeline. `workflow.loom.cs`'s `docker` target uses it to mirror a
common real-world case — don't push an image built from a pull request:

```csharp
.Target("docker", t => t
    .When(ctx => ctx.Variables["build_reason"] != "PullRequest")
    .Step("Build sample docker image", new DockerBuildTask { Tags = ["myapp:$(environment)"] }))
```

```sh
dotnet run workflow.loom.cs -- --target docker                                    # runs it
dotnet run workflow.loom.cs -- --target docker --set build_reason=PullRequest      # skips it, exit code 0
```

A condition that throws (e.g. reading a variable that doesn't exist) fails its target.
`--dry-run` reflects this too — a skipped target shows as `(skipped: condition not met)`
without listing its steps. For a single step, see [Conditional steps and allowed failures](#conditional-steps-and-allowed-failures).
`Workflow.When(...)` sets a condition on the implicit "default" target the same way, for
workflows with no named targets. JSON targets have a simpler `"when"` (see
[Targets](#targets)).

### Targets that ask first: `.RequireConfirmation(...)`

For a target that changes something hard to undo, such as a production deploy or a database
migration, `.RequireConfirmation(...)` makes Loom ask before running it. `$(name)` in the
question is expanded, and secrets in it are redacted:

```csharp
.Target("deploy-production", t => t
    .DependsOn("test")
    .RequireConfirmation("Deploy $(build_version) to production?")
    .Step(...))
```

```text
$ dotnet run workflow.loom.cs -- --target deploy-production
Deploy 1.4.0 to production? Run 'deploy-production'? [y/N]
```

- Loom asks once the plan is known and **before anything runs**, so answering no leaves nothing
  half done: not even `test`, which `deploy-production` depends on, runs. Only `y` or `yes` goes
  ahead. Anything else ends the run with exit code `130`, as Ctrl+C does.
- Only targets in the run ask: `--target test` doesn't. Several targets ask one after the other.
- **Where nobody can answer** (in Azure Pipelines or GitHub Actions, or with input redirected
  from a file or pipe), the run fails at once with exit code `1`, naming the targets, rather than
  waiting for an answer that never comes.
- **`--yes`** (or `-y`) runs them without asking, which is how CI runs a target that asks. The log
  says each was confirmed with `--yes`, so the decision is on record.
- `--dry-run` doesn't ask but lists which targets would, and `--list` marks them `[asks first]`.
- In a JSON project: `"confirm": true`, or the question itself, `"confirm": "Deploy to production?"`.

### Error handling: fail-fast vs. continue-on-error

By default, a failed step stops the rest of its target immediately, cancels any other
targets still in flight as soon as possible, and skips every target that depends
(directly or transitively) on the failed one. Call `.ContinueOnError()` to change that:
independent targets keep running instead of being cancelled, and every failure is
collected and printed together at the end instead of just the first one:

```csharp
return await new Workflow("MyApp")
    .ContinueOnError()
    .Target("lint", t => t.Step(...))
    .Target("build", t => t.Step(...))
    .Target("test", t => t.DependsOn("build").Step(...))
    .Target("all", t => t.DependsOn("lint", "build", "test"))
    .DefaultTarget("all")
    .RunAsync(args);
```

If `lint` fails here, `build` still runs (it doesn't depend on `lint`); if `build` then
fails too, `test` is skipped (it depends on `build`) but the run still finishes instead of
stopping at the first failure, and both `lint`'s and `build`'s errors are listed at the
end. `--continue-on-error` / `--fail-fast` on the command line override whatever
`.ContinueOnError()` set, per run.

### Conditional steps and allowed failures

`when:` on a step runs it only when the condition returns true. It is checked right before the
step would start, so it sees variables that earlier steps set. A skipped step counts as a success.
`continueOnError: true` lets a step fail, after any retries, without failing its target: the
failure is logged as a warning, and listed again at the end of the run.

```csharp
.Target("ci", t => t
    .Step("Test", new DotNetTestTask { Projects = ["tests/MyApp.Tests/MyApp.Tests.csproj"] })
    .Step("Upload coverage", new ExecTask { Command = "codecov" }, continueOnError: true)
    .Step("Push image", new DockerPushTask { Tags = ["myapp:$(git_short_commit)"] },
        when: ctx => ctx.Variables["git_branch"] == "main"))
```

A condition that throws fails the step. `--dry-run` marks these steps `(if its condition holds)`
and `(allowed to fail)`, without evaluating the condition. In JSON, a step takes the same
`"when"` as a target, and `"continueOnError": true`.

### Retries

Pass `retries` to `.Step(...)` for a step that's allowed to fail a few times before it's
treated as a real failure — a network-dependent step like pulling a base image is the
usual case:

```csharp
.Step("Build image", new DockerBuildTask { Tags = ["myapp:$(environment)"] }, retries: 2)
```

That's up to 2 extra attempts (3 total) with no delay between them. Add
`retryDelay: TimeSpan.FromSeconds(5)` to wait before the first retry; the wait doubles
before each later one (5s, 10s, 20s...), up to five minutes. Each attempt logs
`(attempt N/M)`; only the final failure is recorded if every attempt fails. The JSON
format has the same thing as per-step `"retries"` and `"retryDelaySeconds"` numbers (see
below).

### Timeouts and cancellation

Pass `timeout` to `.Step(...)` to bound how long a single attempt is allowed to run:

```csharp
.Step("Build image", new DockerBuildTask { Tags = ["myapp:$(environment)"] }, retries: 2, timeout: TimeSpan.FromMinutes(5))
```

A timed-out attempt is treated exactly like a thrown exception - it's retried if attempts
remain, and reported as a `LoomTaskException` ("timed out after ...") if not. This is only
useful because Loom actually kills the underlying process when a step is cancelled — by a
timeout, by a sibling step's failure in fail-fast mode, or by Ctrl+C — rather than just
walking away and leaving it running in the background. `ProcessRunner` (what every
process-based task, including `exec`, is built on) kills the whole process tree, not just
the top-level process, so a script that spawns its own children doesn't leak them either.
A second Ctrl+C terminates Loom immediately, for a step that ignores cancellation.
The JSON format has the same thing as a per-step `"timeoutSeconds"` number (see below).

### Variables that use other variables, and `$(name)`

A variable's value, or a parameter's default, can use other variables and parameters. They're
resolved when the run starts, in whatever order they were declared:

```csharp
.WithVariable("registry", "myregistry.azurecr.io")
.WithVariable("image", "$(registry)/myapp")
.WithParameter("tag", defaultValue: "dev")
.Step("Build image", new DockerBuildTask { Tags = ["$(image):$(tag)"] })
```

A reference to a name that isn't defined, or variables that refer to each other in a loop, fail
the run before anything starts. A value given with `--set` or read from an environment variable
is used as it is, never expanded. A value a step sets (`captureStdoutAs`, `git-info`) isn't known
when the run starts, so use it in the step itself: `Tags = ["$(image):$(git_version)"]`.

`$(name)` is the text `$(name)` itself, for a tool that uses the same syntax, such as an MSBuild
property: `Arguments = ["build", "-p:OutDir=$(SolutionDir)out"]`.

### Secrets

`.WithSecret(key, value)` works exactly like `.WithVariable(key, value)` - the value is
usable in `$(name)` expansion and steps see it normally - except its resolved value (default
or overridden with `--set`) is replaced with `***` everywhere Loom logs, including
subprocess stdout/stderr streamed through a task like `exec` or `dotnet-build`, Azure
Pipelines annotations, `--dry-run` plans, and error text:

```csharp
.WithSecret("connection_string", "Server=...;Password=...;")
```

When a step produces the secret at runtime, declare it by name alone. `exec` then keeps the
captured output out of the log, and the value is redacted once it's set. Standard error is still
logged, unless it's captured into a secret with `captureStderrAs` or `logOutput` is false:

```csharp
.WithSecret("access_token")
.Step("Get token", new ExecTask
{
    Command = "az",
    Arguments = ["account", "get-access-token", "--query", "accessToken", "-o", "tsv"],
    CaptureStdoutAs = "access_token",
})
```

A custom task that produces a secret should set the variable before logging anything that
contains it; `context.Workflow.IsSecret(name)` says whether a variable was declared secret.
`context.Workflow.SetSecret(name, value)` sets a variable and makes it a secret in one go, declared
or not, redacting the value from before it is set: the way for a task that fetches a secret, as
`azure-keyvault-secret` does. For
a multi-line secret such as a PEM key, each line of four or more characters is redacted too.

Redaction only touches *log output* - the actual files a task writes (e.g. `render-template`'s
output) still contain the real value, since that's the point of writing them. The JSON
format has a project-level `"secrets"` array naming the variables to redact, including ones
only set at runtime (see below).

### A step can produce a variable for later steps

Every variable so far comes from `.WithVariable`/`.WithSecret` or `--set`, fixed before the
run starts — but a step can also compute something at runtime and make it available to
later steps' `$(name)` expansion, by writing straight to `context.Workflow.Variables`
(a thread-safe `ConcurrentDictionary<string, string>`, since steps can run concurrently):

```csharp
.Step("Capture .NET SDK version", new ExecTask { Command = "dotnet", Arguments = ["--version"], CaptureStdoutAs = "dotnet_sdk_version" })
.Step("Build ($(dotnet_sdk_version))", new DotNetBuildTask { Project = "MyApp.csproj" })
```

`exec`'s `captureStdoutAs` input (shown above) is the built-in way to turn a command's
output into a variable — the same shape as ADO's `##vso[task.setvariable]` or GitHub
Actions' `$GITHUB_OUTPUT`, for things like a computed version number or a git SHA that
later steps need. A custom task or inline step can do the same thing directly:
`ctx.Workflow.SetVariable("key", value);`. `workflow.loom.cs`'s `build` target does exactly
the `dotnet --version` example above.

A value the run is given for the same name wins over a step's: one from `--set`, a `--variables`
file, the environment's variables file or user secrets. So `--set dotnet_sdk_version=10.0.100`
stays as it is. That goes for every built-in task and for `SetVariable` and `SetSecret`; writing
to `ctx.Workflow.Variables` directly replaces the given value.

**Two steps that set the same name.** A run has one set of variables, so the last step to set a name
wins. Two `git-version` steps both set `build_version`; if their targets can run at the same time,
either could get the other's version. Give each a `VariablePrefix`:

```csharp
.Target("api", t => t
    .Step("API version", new GitVersionTask { TagPrefix = "api/v", Projects = ["src/Api/Api.csproj"], VariablePrefix = "api_" })
    .Step("Pack API", new DotNetPackTask { Project = "src/Api/Api.csproj", Version = "$(api_version)" }))
.Target("web", t => t
    .Step("Web version", new GitVersionTask { TagPrefix = "web/v", Paths = ["web/**"], VariablePrefix = "web_" })
    .Step("Build web image", new DockerBuildTask { Context = "web", Tags = ["web:$(web_version)"] }))
```

[`--dry-run`](#dry-run) says when two steps collide like this.

One thing this can't do: `--dry-run` never executes anything, so it can't know a value a
step would only compute at runtime — a display name referencing one shows up unexpanded
(`$(dotnet_sdk_version)`) rather than failing the whole plan.

### Dry run

`--dry-run` resolves the same waves/targets/steps a real run would (so an unknown target,
a bad `--step` filter, or a dependency cycle is still caught) and prints the plan instead
of executing anything:

```text
$ dotnet run workflow.loom.cs -- --dry-run

Dry run for target 'all' - nothing will be executed:

Wave 1 (these targets run concurrently):
  [transform] Switch appsettings to dev
  [transform] Copy generated config into dist/
  [transform] Render web.config for dev
  [build] Build Loom.slnx

Wave 2 (these targets run concurrently):
  [test] Run all tests
  [package] Archive dist/

Wave 3:
  [all] (no steps)

No problems found.
```

The variables a step sets are listed under it, so you can see where a `$(name)` comes from:

```text
  [build] Capture .NET SDK version
      sets dotnet_sdk_version
```

An inline C# step can't say what it sets, so nothing is listed for it.

Finally steps (below) appear as `[target] (finally) ...` lines, and the workflow's own under
a closing `Finally (always runs):` heading.

It then checks the steps it would run, in order, for what would make a real run fail:

- a required input that isn't given, an input the task doesn't have, or an option set both as a
  property and as an input (for tasks that describe their inputs, as the built-in ones do);
- a `$(name)` in a display name, an input or a task's option that nothing defines: no variable,
  parameter or `--set`, and no earlier step that sets it (`exec`'s `captureStdoutAs`,
  `captureStderrAs` and `captureExitCodeAs`, `git-info`'s `git_*` variables).

Any of those makes the dry run exit with 1, so `--dry-run` works as a check in CI:

```text
Problems (a real run would fail):
  [build] Build: missing required input 'project'.
  [deploy] Push: $(image_tag) isn't defined: no variable, parameter or earlier step sets it. Set it with --set image_tag=<value>, or write $$(image_tag) for the text itself.

Found 2 problems.
```

A program that a step would run but this machine doesn't have is listed under `Not on this
machine:`. That isn't a problem with the plan, which may be for a build agent, so it doesn't
change the exit code; [`loom doctor`](#checking-a-machine-loom-doctor) checks more, and does.

Variables that could end up with a value you didn't mean are listed too. They don't change the exit
code, and a real run doesn't mention them:

```text
Variable name collisions:
  build_version, build_tag: set by [api] Version and [web] Version, which can run at the same time or in either order, so the value kept depends on timing. Give each its own variablePrefix, or make one run after the other.
  [deploy] Read the URL replaces the workflow's parameter site_url. Have it set another name, or rename the parameter.

Set more than once, in this order (the last value is kept):
  status: [test] Check the API, then [test] Check the site
```

Steps collide when nothing orders them: they are in targets where neither depends on the other,
directly or through others, or are parallel steps of one target. A name given with `--set` isn't
listed, since no step replaces it, and nor is one that only an inline step sets.

An inline C# step may set any variable, so a `$(name)` that only it could have set is listed
under `Unknown until run:` rather than as a problem. A task that sets variables says which ones
by implementing `ISetsVariables` (see [Plugins](#plugins-adding-a-task-without-looms-source));
any other task is taken to set none. Conditions aren't evaluated for steps, so a step that
wouldn't run is checked anyway, and a target skipped because its condition isn't met or it's
up to date isn't checked.

**For tools: `--dry-run --json`.** The same plan and findings as JSON, on standard output:

```json
{
  "version": 1,
  "workflow": "MyApp",
  "ok": true,
  "requested": ["pack"],
  "targets": [
    {
      "name": "pack", "wave": 1, "status": "runs", "conditionError": null, "dependsOn": [], "exclusive": [], "confirm": false, "parallelSteps": false,
      "steps": [
        { "name": "Version", "task": "git-version", "sets": ["build_version", "build_tag"], "conditional": false, "continueOnError": false, "retries": 0, "timeoutSeconds": null }
      ],
      "finally": []
    }
  ],
  "finally": [],
  "problems": [],
  "unknownUntilRun": [],
  "collisions": [],
  "setInOrder": [],
  "programsNotFound": [],
  "warnings": []
}
```

- `status` is `runs`, `conditionNotMet` or `upToDate`. A target that would be skipped still has its steps.
- `task` is null for an inline C# step, which may set variables that `sets` can't show.
- `problems` and `unknownUntilRun` have a `location` and a `message`. `ok` is false, and the exit code 1,
  when there are any `problems`.
- A required parameter without a value is one of the `problems`, so there's still a plan. Without `--json`,
  it stops the dry run.
- `programsNotFound` has each program's `name`, what it's `neededBy`, and a `fix`. `warnings` come from
  `--affected` and the like, with which each target also has a `reason`.
- An error such as an unknown target gives no JSON: only a message on standard error, and exit code 1.
- Secrets are redacted. `version` goes up if the shape changes in a way that would break a reader.

### Finally steps: cleanup that always runs

`.Finally(...)` adds steps that run after a target's own steps, whether they succeeded,
failed or were stopped by Ctrl+C. Starting and stopping a database around integration tests
is the usual case:

```csharp
.Target("integration", t => t
    .DependsOn("build")
    .Step("Start database", new DockerComposeUpTask { Services = ["db"] })
    .Step("Integration tests", new DotNetTestTask { Projects = ["tests/Integration/Integration.csproj"] })
    .Finally(f => f.Step("Stop database", new DockerComposeDownTask())))
```

- A target's finally steps run only if one of its own steps started. If the target was
  skipped (its condition, a failed dependency, or a `--step` filter that matches none of its
  steps), they don't run.
- They run in order, and each runs even if one before it failed. A failure among them fails
  the target, so what depends on it is skipped.
- The run's cancellation (Ctrl+C, or fail-fast after another target failed) doesn't stop them;
  a step's own `timeout` still does. A second Ctrl+C still ends Loom at once.
- `--step` doesn't filter them, and they can have `retries` and `timeout` like any step.
- The builder passed to `.Finally(...)` only adds steps: `.DependsOn`, `.When`, `.Parallel`,
  `.Description` and a nested `.Finally` throw there.

`Workflow.Finally(...)` adds steps that run once after everything else, whatever happened,
as long as the run started (an unknown target or a missing parameter stops it before then).
Their failures are reported under `(finally)`.

### Parameters: values a run needs

`.WithParameter(...)` declares a value the run is given rather than one the workflow
defines. It is used like a variable, `$(name)`, and takes its value from, in order:
`--set name=value`, a `--variables` file, user secrets (see
[Secrets from outside the command line](#secrets-from-outside-the-command-line)), the
environment variable named by `fromEnvironment` (an empty one counts as unset), then
`defaultValue`. A parameter with no default is required:

```csharp
.WithParameter("version", "The package version")
.WithParameter("nuget_api_key", "API key for nuget.org", fromEnvironment: "NUGET_API_KEY", secret: true)
.WithParameter("configuration", defaultValue: "Release")
```

Every missing parameter is reported before anything runs, including with `--dry-run`, and
the run exits with code 1:

```text
loom: Missing required parameters; set each with --set <name>=<value>:
  version - The package version
  nuget_api_key - API key for nuget.org (or set the environment variable NUGET_API_KEY)
```

`secret: true` redacts the value as `.WithSecret(...)` does. Reading a secret from the
environment keeps it off the command line, where it could end up in shell history or a
process listing. A parameter can't share its name with a variable.

A parameter only one target needs, such as an API key for `publish`, shouldn't be demanded
for every run. Name it on that target with `.Requires(...)`: a parameter with no default that
targets require is required only when one of them is in the run.

```csharp
.WithParameter("nuget_api_key", "API key for nuget.org", fromEnvironment: "NUGET_API_KEY", secret: true)
.Target("publish", t => t.Requires("nuget_api_key").Step(...))
```

```text
$ dotnet run workflow.loom.cs -- --target publish
loom: Missing required parameters; set each with --set <name>=<value>:
  nuget_api_key - API key for nuget.org (or set the environment variable NUGET_API_KEY) [needed by 'publish']
```

### Secrets from outside the command line

A value given with `--set` ends up in shell history and process listings. There are three ways
to keep a secret off the command line.

**A variables file**: `--variables <file>` sets variables and parameters from a file, as `--set`
would. A `.json` file holds one object of names and values (strings, numbers or true/false):

```json
{ "nuget_api_key": "oy2...", "configuration": "Debug" }
```

Any other file is read as `.env` lines: `name=value`, `#` comments, an optional leading
`export`, and values optionally in quotes (double quotes understand `\n`, `\t` and `\"`;
single quotes keep everything as written):

```sh
# local.env - keep it out of git
nuget_api_key=oy2...
export greeting="hello\nworld"
```

```sh
dotnet run workflow.loom.cs -- --target publish --variables local.env
```

`--variables` can be repeated; a later file wins over an earlier one, and `--set` wins over
both, whatever the order. A missing or malformed file fails the run before anything starts. A
value from a file is redacted only if its name is declared secret (`secret: true` on the
parameter, or `.WithSecret(name)`), so declare it.

**.NET user secrets**: `.WithUserSecrets(id)` (`"userSecretsId"` in JSON) reads the
`secrets.json` that `dotnet user-secrets` keeps in your user profile, outside the repository:

```sh
dotnet user-secrets set nuget_api_key oy2... --id my-workflow
```

```csharp
new Workflow("MyApp")
    .WithUserSecrets("my-workflow")
    .WithParameter("nuget_api_key", "API key for nuget.org", fromEnvironment: "NUGET_API_KEY", secret: true)
```

Every value read from user secrets is redacted, declared or not. `--set`, `--variables` and
[the environment's file](#settings-per-environment-loomenvironmentjson) win over them; they win
over a parameter's environment variable and default, so a CI build that
has no user secrets falls back to the environment. A missing file is fine: nobody has set any
yet. The id is any name of letters, digits, `-`, `_` and `.`; a GUID avoids clashing with
another project's secrets.

**An environment variable**: `fromEnvironment` on a parameter, above. This is the usual choice
in CI, where secrets arrive as environment variables.

**A secret store**: `azure-keyvault-secret` reads a secret from Azure Key Vault while the workflow
runs (see [Azure](#azure-sign-in-as-a-service-principal-push-to-azure-container-registry-and-read-key-vault-secrets)),
so the pipeline holds no copy of it at all.

### Settings per environment: `loom.<environment>.json`

When the run has an environment, Loom reads `loom.<environment>.json`, or
`loom.<environment>.env`, from the working directory if one is there. So each environment's
settings live in a file beside the workflow, rather than in `--set` lines in each pipeline:

```json
// loom.staging.json
{ "region": "eu-west-1", "replicas": 2, "app_url": "https://staging.example.com" }
```

```sh
dotnet run workflow.loom.cs -- --environment staging     # region=eu-west-1, replicas=2, ...
dotnet run workflow.loom.cs -- --environment prod        # reads loom.prod.json instead
```

The files take the same formats as `--variables` (above). The environment is `$(environment)`
as the run will see it:
- `--environment` or `--set environment=...`, or a `--variables` file;
- else the workflow's own `environment` variable, so `.WithVariable("environment", "dev")`
  reads `loom.dev.json` with no flags at all;
- else a parameter named `environment`, from its environment variable or default.

An environment with no file is fine, and so is a workflow with no environment. The log says
which file was read and how many values it set, as does `--dry-run`. Having both a `.json` and a
`.env` file for one environment is an error, as is a file that can't be read. Only a plain name
(letters, digits, `-`, `_`, `.`) picks a file. For a C# workflow the working directory is where
you run it, normally beside `workflow.loom.cs`; the `loom` CLI uses the project file's folder.

Where a value comes from, first wins:
1. `--set` and `--environment`
2. `--variables` files, the later file first
3. the environment's file
4. .NET user secrets
5. a parameter's environment variable
6. the workflow's own values and parameter defaults

As with `--variables`, a value from the file is redacted only if its name is declared secret. A
file meant for one machine, holding secrets, belongs in `.gitignore`. One holding an
environment's ordinary settings belongs in the repository, next to the workflow.

### Listing targets: `--list` and `--help`

`--list` prints the targets and parameters without running anything, and without needing
the parameters to be set. `.Description(...)` on a target gives it a summary line:

```text
$ dotnet run workflow.loom.cs -- --list
Targets:
  transform      Generate appsettings.json and web.config for the chosen environment into dist/
  build          Build the solution in Release
  test           Run every test project, in parallel [depends on: build]
  package        Zip dist/ into dist.zip [depends on: transform, build]
  all (default)  Everything that runs without docker, helm or the network [depends on: transform, test, package]
  ...

Parameters (set with --set <name>=<value>):
  environment   Which appsettings overlay to apply (default: dev)
  build_reason  Why the build is running; PullRequest skips docker (default: Manual, or environment variable BUILD_REASON)
```

`--list --json` prints the same as JSON, for editors and other tools. It works the same for
`loom run x.loom.json --list --json`. A secret parameter's default is left out:

```json
{
  "version": 1,
  "workflow": "Loom self-build",
  "defaultTarget": "all",
  "targets": [
    { "name": "test", "description": "Run every test project, in parallel", "default": false, "dependsOn": ["build"], "requires": [], "exclusive": [], "confirm": false },
    { "name": "publish", "description": "Push artifacts/packages to nuget.org (needs NUGET_API_KEY)", "default": false, "dependsOn": [], "requires": ["nuget_api_key"], "exclusive": [], "confirm": false }
  ],
  "parameters": [
    { "name": "nuget_api_key", "description": "nuget.org API key for publish", "required": true, "requiredBy": ["publish"], "secret": true, "default": null, "fromEnvironment": "NUGET_API_KEY" }
  ]
}
```

`defaultTarget` is null when there's no default. A required parameter with an empty
`requiredBy` is needed by every run; otherwise, only by runs that include one of those targets.
`version` goes up if the shape changes in a way that would break a reader.

### A picture of the targets: `--graph`

`--graph` prints the targets and their dependencies as a [Mermaid](https://mermaid.js.org/)
flowchart, for a README, a pull request or a wiki. Arrows follow the order things run in, the
default target is marked, and each description is a second line in its box:

```text
$ dotnet run workflow.loom.cs -- --graph
flowchart LR
  t0["build<br/>Build the solution in Release"]
  t1["test<br/>Run every test project, in parallel"]
  t2["all (default)"]
  t0 --> t1
  t1 --> t2
  classDef defaultTarget stroke-width:3px
  class t2 defaultTarget
```

Put it in a ` ```mermaid ` block and GitHub, GitLab and Azure DevOps draw it; or save it as a
`.mmd` file for other tools. With `--target`, the graph shows only what that run would include,
honouring `--skip` and `--no-deps`. Like `--list`, it runs nothing and needs no parameters.

### Checking a machine: `loom doctor`

`loom doctor` checks that a machine has what a workflow needs, without running any of it: on a new
laptop, on a build agent, or when a step fails for want of something. Without a file, it checks the
workflow in the current directory. `--doctor` does the same without the tool:
`dotnet run workflow.loom.cs -- --doctor`.

```text
$ loom doctor
Shop: checking that this machine can run target 'build'

  ok    Loom       0.14.0
  ok    .NET SDK   10.0.100 (global.json asks for 10.0.100)
  FAIL  npm        not found; needed by 'build'
                   Install Node.js: https://nodejs.org/en/download
  ok    docker     /usr/bin/docker
  warn  az         not found; only 'deploy' would use it
                   Install the Azure CLI: https://learn.microsoft.com/cli/azure/install-azure-cli
  warn  api_key    this parameter has no value; only 'deploy' would use it
                   Use --set api_key=<value>, or set the environment variable SHOP_KEY.
  warn  git hooks  not installed in this clone: pre-commit
                   Run: loom hooks install workflow.loom.cs

Found 1 problem, 3 warnings.
```

It checks:

- the programs the steps run, on the `PATH`: `git`, `docker`, `az`, and whatever `exec` is given;
- the .NET SDK, if a step runs `dotnet` or it's a C# workflow, by asking `dotnet` whether it has
  one that `global.json` allows;
- that each parameter has a value, from `--set`, a file, an environment variable or a default;
- that the workflow's git hooks are installed in this clone (not in CI, where they don't run);
- for a C# workflow, that it uses the same version of Loom as the `loom` command.

What the default target needs is a failure if it's missing, and the exit code is 1. What only
other targets need is a warning, so a laptop that builds needn't be able to deploy. Name a target
to check what that takes, with the options you'd run it with:
`loom doctor --target deploy --environment staging`. With no default target, it checks them all.

A few more things to know:

- What only runs if a condition holds is a warning, and so are hooks and Loom's own version.
- It looks for programs but doesn't start them, other than `dotnet` and `git`. It can't tell that
  Docker isn't running, or that nobody has signed in to Azure.
- It can't see what an inline C# step runs, so it lists those under `Not checked:`. A plugin's task
  says what it runs by implementing `IRunsPrograms` (see [Plugins](#plugins-adding-a-task-without-looms-source)).
- A C# workflow has to start to be checked. If it can't, because of the SDK for example, that's the
  one thing `loom doctor` reports. It needs Loom 0.14.0 or later in its `#:package` lines.
- `--json` prints the same for tools: `ok`, then `checks`, each with a `name`, a `status` (`ok`,
  `warning` or `fail`), a `message` and a `fix` or null, then `notChecked`.

### Choosing what runs: `--target`, `--skip` and `--no-deps`

`--target` can be given more than once; the targets and everything they depend on run as one
plan, each target once. `--skip <name>` leaves a target out (what depends on it still runs, on
the assumption that its results are already there), and `--no-deps` runs only the targets you
named:

```text
dotnet run workflow.loom.cs -- --target test --target package   # both, sharing "build"
dotnet run workflow.loom.cs -- --target test --skip build       # rerun the tests only
dotnet run workflow.loom.cs -- --target test --no-deps          # the same, for any number of dependencies
```

`--dry-run` shows the resulting plan. An unknown name given to `--skip` is an error, as for `--target`.

`--help` (or `-h`) prints the options every workflow accepts, followed by the same list.
`RunArguments.OptionsHelp` holds that options text, for a host that prints its own help.

### Running only what a change affects: `--affected-since` and `--affected-files`

In a repository with several projects, a pull request that touches one of them shouldn't have to
build and test them all. Say which files each target is about with `.Paths(...)`:

```csharp
.Target("restore", t => t.Step(...))
.Target("lib", t => t.Paths("libs/core/**").DependsOn("restore").Step(...))
.Target("test-api", t => t.Paths("src/Api/**", "tests/Api/**").DependsOn("lib").Step(...))
.Target("test-web", t => t.Paths("apps/web/**", "!**/*.md").Step(...))
.Target("test", t => t.DependsOn("test-api", "test-web"))
```

and run only the ones a change affects:

```text
dotnet run workflow.loom.cs -- --target test --affected-since origin/main
```

A target runs when:

- a changed file matches its paths or is in its project (below), or a target it depends on is affected: a change to
  `libs/core` runs `test-api` too;
- something that runs needs it: `test-api` still gets `restore` and `lib`, changed or not;
- it has steps but doesn't say which files it's about, so Loom can't tell, and it was asked for, by name or through a
  target such as `test` that only groups others. `restore` was only asked for by `lib`, so it runs
  when `lib` does, and doesn't make `lib` affected.

The rest show as `not affected` in the summary, and aren't failures. If nothing is affected, no
target runs and the run succeeds. `--dry-run` says why each target runs or doesn't:

```text
1 changed file(s) since origin/main (1a2b3c4, and uncommitted):
  [restore] not affected: nothing that needs it is affected
  [test-web] runs: apps/web/index.ts changed
  [lib] not affected: no changed file matches libs/core/**
  [test-api] not affected: no changed file matches src/Api/**, tests/Api/**
  [test] runs: it groups 'test-web', which runs
```

- Paths work like `.Incremental(...)`'s patterns: relative to the working directory, which they
  can't leave, with `!` to exclude, `{js,ts}` for either and `$(name)` expanded. With only excludes, everything else
  counts. An incremental target with neither paths nor a project uses its `inputs`.
- `.Project("src/Api/Api.csproj")` is about a .NET project: its folder, and the folder of each
  project it references, directly or not. With paths as well, either counts, and their excludes
  apply to the folders too: `.Project("src/Api/Api.csproj").Paths("!**/*.md")`. References are read
  from the project files' XML, so one that an import adds is missed; add its folder with
  `.Paths(...)`. One that needs an MSBuild property is missed too, with a warning.
- `.AffectsEverything("global.json", "Directory.Build.props")` on the workflow lists the files that
  matter to every target: a change to one makes them all affected. The workflow file always counts,
  and so do the files a JSON project includes. Other code a C# workflow uses, such as a
  `#:project` it references, doesn't unless you list it. Nor does the workflow file if you compile
  the workflow into an ordinary project.
- `--affected-since <ref>` takes a branch, tag or commit, and compares with the commit where `HEAD`
  split from it, so what others have since added to `main` doesn't count. A deleted file counts,
  and a renamed one counts as both paths. Uncommitted and untracked files count too, except in CI;
  `--uncommitted` and `--no-uncommitted` choose.
- In a pull request build in Azure Pipelines or GitHub Actions, `--affected` is `--affected-since` the
  branch it would merge into, such as `origin/main`. Anywhere else it's an error.
- In CI, fetch the full history (`fetch-depth: 0`), or that commit may not be there, which is an error.
- With `--list`, any of these lists only the targets that would run. In `--list --json` each also has
  a `reason`, and `affected`, which is false for one that only runs because another needs it. See
  [A monorepo pipeline](#a-monorepo-pipeline-only-what-a-pull-request-affects) for a job per target.
- `--affected-files <file>` takes the list from elsewhere: one path per line, relative to the
  working directory (or absolute), or separated by NULs as `git diff -z` writes them. `-` reads standard input:
  `git diff --name-only --relative HEAD~1 | loom run build.loom.json --affected-files -`.
- Patterns can't match a change outside the working directory, but a project reference or an
  included file there still counts.
- In JSON, a target has `"paths": ["apps/web/**"]` and `"project": "src/Api/Api.csproj"`, and
  `"affectsEverything"` goes at the top level. In a matrix, `$(matrix.axis)` gives each combination
  its own.
- A JSON target with none of these, defined in an included file in a subfolder, such as
  `apps/web/web.loom.json`, is about that folder. If the file's targets work on something else,
  give them `paths`; `["**"]` is every file. An included file beside the main one or outside the
  working directory, such as `../shared/dotnet.loom.json`, gets no such default.

### Git hooks: `loom hooks`

A workflow can say which targets git runs before a commit or a push, so the checks are the same ones
CI runs:

```csharp
.Hook("pre-commit", "format-check", "lint")
.Hook("pre-push", "test")
```

```json
"hooks": {
  "pre-commit": { "targets": ["format-check", "lint"] },
  "pre-push": { "targets": ["test"] }
}
```

That's in the workflow, so it's shared with everyone and changes with the branch. It does nothing
until git calls Loom, which each person sets up once in their own clone, since git never shares hooks.
With the [`loom` tool](#packages) installed:

```
loom hooks install                  # the only workflow in this folder, or name it
loom hooks list                     # what each hook runs, and whether it's installed
loom hooks run pre-commit           # try one without committing; --verbose shows all the output
loom hooks uninstall
```

- Only the targets that the hook's files affect run, going by their `.Paths(...)` and
  `.Project(...)` as [above](#running-only-what-a-change-affects---affected-since-and---affected-files).
  A target the hook names that has neither always runs. The files are the staged ones for
  `pre-commit`, `prepare-commit-msg`, `commit-msg` and `pre-merge-commit`; those in the commits
  being pushed for `pre-push`; and those the merge changed for `post-merge`. Any other hook runs all
  its targets.
- Targets see the files as they are on disk, including changes you haven't staged.
- A hook prints a line per target. If a target fails, it prints that target's output too.
- The workflow can be in any folder of the repository. Its targets run in that folder. In JSON,
  `hooks` goes in the main file, not an included one.
- `install` writes a script for each hook to `.loom/hooks` at the repository's root, which git
  ignores, and points git's `core.hooksPath` there. Run it again after adding a hook; changing a
  hook's targets needs nothing. Each `git worktree` needs its own install.
- Until the hooks are installed, running the workflow says so, with the command to use. It doesn't in
  CI, with `LOOM_HOOKS=0`, or if another tool has set `core.hooksPath`.
- Hooks already in `.git/hooks`, such as Git LFS's, still run, before Loom's. If `core.hooksPath` is
  already set, by Husky for example, `install` stops and says so; `--force` replaces it, and
  `uninstall` puts it back.
- If the repository's tool manifest has `LoomRunner.Cli`, the hooks use that version
  (`dotnet loom`). Otherwise they use the `loom` on the `PATH`.
- `git commit --no-verify` skips the hooks once, and `LOOM_HOOKS=0` turns Loom's off. They never run
  in CI.

A step can work on just the hook's files, and a formatter's fixes can go into the commit:

```csharp
.Target("format", t => t
    .Paths("apps/web/**/*.ts")
    .Step("Prettier", new ExecTask { Command = "npx", Arguments = ["prettier", "--write", "$(hook.files)"] }))
.Hook("pre-commit", ["format", "lint"], restage: true)
```

```json
"hooks": { "pre-commit": { "targets": ["format", "lint"], "restage": true } },
"targets": {
  "format": {
    "paths": ["apps/web/**/*.ts"],
    "steps": [ { "task": "exec", "inputs": { "command": "npx", "arguments": ["prettier", "--write", "$(hook.files)"] } } ]
  }
}
```

- `$(hook.files)` is the hook's files that the target is about, or all of them if it doesn't say.
  Deleted files are left out. It has to be a whole item of a list input, and becomes one item per
  file, relative to the folder the step runs in. A step that uses it is skipped when there are none.
  An inline C# step has them in `context.HookFiles`.
- It isn't set in other runs. To use the same target there, give it a value for them, such as
  `.WithVariable("hook.files", ".")`; a hook uses its files instead.
- All the files go on one command line, and Windows limits how long that can be. If a hook can have
  hundreds of files, as a `pre-push` might, give the tool a folder instead.
- With `restage`, for `pre-commit` only, staged files that the targets change are added to the commit.
  If they change a file that also has changes you haven't staged, the commit stops, since adding it
  would commit those too: stage or stash them first. New files that a target makes aren't added.
- In `commit-msg` and `prepare-commit-msg`, `$(hook.message_file)` is the file with the commit message.
  To check the message, use [`commit-message`](#commit-messages).

#### Git hooks in a monorepo

Git has one set of hooks for the whole repository. With one workflow at the root, each project's
targets say which files they're about, so a commit runs only what it touches. Here an API in .NET and
a front end in JavaScript share a `pre-commit` hook:

```json
{
  "variables": { "hook.files": "." },
  "hooks": {
    "pre-commit": { "targets": ["format-api", "format-web"], "restage": true },
    "pre-push": { "targets": ["test-api", "test-web"] }
  },
  "targets": {
    "format-api": {
      "paths": ["src/Api/**/*.cs"],
      "steps": [ { "task": "exec", "inputs": { "command": "dotnet", "workingDirectory": "src/Api", "arguments": ["format", "whitespace", "--include", "$(hook.files)"] } } ]
    },
    "test-api": {
      "project": "tests/Api.Tests/Api.Tests.csproj",
      "steps": [ { "task": "dotnet-test", "inputs": { "project": "tests/Api.Tests/Api.Tests.csproj" } } ]
    },
    "format-web": {
      "paths": ["apps/web/**/*.{js,ts}"],
      "steps": [ { "task": "exec", "inputs": { "command": "npx", "workingDirectory": "apps/web", "arguments": ["prettier", "--write", "$(hook.files)"] } } ]
    },
    "test-web": {
      "paths": ["apps/web/**"],
      "steps": [ { "task": "exec", "inputs": { "command": "npm", "workingDirectory": "apps/web", "arguments": ["test"] } } ]
    }
  }
}
```

Projects can keep their targets in their own files and [`include`](#sharing-targets-between-projects-include)
them, or have a workflow each, with its own hooks:

```
loom hooks install apps/web/web.loom.json src/Api/api.loom.json
```

- Each hook runs every workflow that has it, one after the other, and stops at the first that fails.
- Installing a workflow keeps those already installed, so `loom hooks install` in one project's folder
  doesn't undo another's. `loom hooks uninstall` removes them all.
- A target that doesn't say which files it's about doesn't run for a change in another workflow's
  folder, unless its own workflow is in a folder above that one.

#### Moving from Husky, Husky.Net or lefthook

Make each command a target, name the targets in `hooks`, remove the old tool as below, then run
`loom hooks install`. Everyone else does the last two steps in their clone after pulling:
`git config --unset core.hooksPath` (or `lefthook uninstall`), then `loom hooks install`.

| | Where the commands are | Staged files | Adding fixes to the commit | Removing it |
| --- | --- | --- | --- | --- |
| Loom | `hooks` and `targets` | `$(hook.files)` | `"restage": true` | `loom hooks uninstall` |
| Husky, lint-staged | `.husky/pre-commit`; `lint-staged` in `package.json` | added to the end of the command | automatic | `git config --unset core.hooksPath`, delete `.husky`, and take `husky` out of `package.json`, including its `prepare` script, which would set it up again |
| Husky.Net | `.husky/pre-commit`, `.husky/task-runner.json` | `${staged}` | `git add` in a task | `git config --unset core.hooksPath`, delete `.husky`, take `Husky` out of the tool manifest, and any target that runs `husky install` out of the project files |
| lefthook | `lefthook.yml` | `{staged_files}` | `stage_fixed: true` | `lefthook uninstall`, since its scripts are in `.git/hooks` and would still run before Loom's |

- A `glob` or `include` pattern becomes the target's `paths`, relative to the workflow's folder.
  `*` stays in one folder: for every folder, `*.{js,ts}` becomes `**/*.{js,ts}`.
- lint-staged hides unstaged changes in a partly staged file while it runs. Loom doesn't: it checks the
  file as it is on disk, and with `restage` stops the commit if a target changes it.

### Run summary

A run ends by logging each target's outcome and how long it took, followed by the
workflow's finally steps if it has any:

```text
Summary:
  build      succeeded in 0.8s
  lint       failed after 1.2s
  publish    skipped: a dependency failed
  docs       skipped: condition not met
  (finally)  succeeded in 0.1s
```

A target stopped part-way by Ctrl+C or by fail-fast shows `cancelled after ...`; one that
never started shows `not run`. A target skipped by `.Incremental(...)` (below) shows `up to date`,
and one `--affected-since` or `--affected-files` left out shows `not affected`.

### Run report: `--report <file>`

`--report run.json` writes a JSON report when the run ends, whatever the result, for a CI job
or dashboard to read. Names and messages are redacted like the log.

```json
{
  "version": 1,
  "workflow": "Loom self-build",
  "target": "all",
  "result": "failed",
  "exitCode": 1,
  "startedAt": "2026-12-21T22:32:26.1+00:00",
  "durationSeconds": 9.2,
  "targets": [
    { "name": "build", "status": "succeeded", "durationSeconds": 1.4 },
    { "name": "test", "status": "failed", "durationSeconds": 6.8 },
    { "name": "all", "status": "skipped-dependency-failed", "durationSeconds": null }
  ],
  "steps": [
    { "target": "build", "name": "Build Loom.slnx", "finally": false, "status": "succeeded",
      "attempts": 1, "startSeconds": 0.1, "durationSeconds": 1.3, "error": null }
  ],
  "failures": [ { "target": "test", "step": "Test Loom.Core.Tests", "message": "..." } ]
}
```

- `result` is `succeeded`, `failed` or `cancelled`.
- A target's `status` is `succeeded`, `failed`, `skipped-condition`, `skipped-dependency-failed`,
  `up-to-date`, `not-affected`, `cancelled` or `not-run`. The workflow's finally steps appear as `(finally)`.
- A step's `status` is `succeeded`, `failed`, `failed-allowed` (`continueOnError`), `skipped-condition` or
  `cancelled`; steps that never started aren't listed. `startSeconds` is from the start of the run.
- The report is only written once the run starts: not for `--dry-run`, `--list`, an unknown
  target or a missing parameter. If it can't be written, that's an error, and a run that had
  succeeded exits with 1.

### Log file: `--log-file <file>`

`--log-file <file>` also writes the run's log to a file, debug entries included, while the
console stays at its usual level. Keep it as a CI artifact and turn to it when a run fails,
without having to run again with `--verbose`:

```sh
dotnet run workflow.loom.cs -- --target test --log-file artifacts/logs/test.log
```

- Debug entries include every command a task runs, where it ran, and its exit code and duration
  (`Running: git rev-parse HEAD (in ...)`), plus the names, not the values, of environment
  variables set for it. `--verbose` shows the same on the console.
- Secrets are redacted in the file, as they are on the console, command lines included.
- Lines carry the date and milliseconds: `2026-12-22 21:40:05.123 dbug: ...`.
- An existing file is replaced, so each file holds one run; its folder is created if needed.
- CI logging commands (log groups, annotations) only go to the console.
- It's only written for a run, not for `--dry-run` or `--list`. A file that can't be created
  fails the run before any step starts.

### Incremental targets: skip what hasn't changed

`.Incremental(...)` skips a target when nothing it depends on has changed since its last
successful run:

```csharp
.Target("transform", t => t
    .Incremental(
        inputs: ["samples/appsettings*.json", "samples/web.config.scriban"],
        outputs: ["dist/appsettings.json", "dist/web.$(environment).config"],
        variables: ["environment"])
    .Step(...))
```

The target is up to date, and skipped, when all of these are the same as last time:

- the files the `inputs` patterns match, and their contents;
- the values of the `variables`;
- the target's steps: each one's task, display name and inputs, with `$(name)` expanded;
- the files the `outputs` patterns match, and their contents (so deleting or editing an
  output makes the target run again).

Patterns are relative to the working directory and can't leave it; `**` matches any number of
folders, a leading `!` excludes, and `$(name)` is expanded. Contents are compared by hash, not
by timestamp, so a fresh checkout or a touched file isn't a change.

- An up-to-date target counts as a success: what depends on it still runs. If it depends on a
  target that produces its inputs, list those files as inputs and it reruns when they change.
- A typed task property isn't part of the comparison by itself. If it uses a variable
  (`Configuration = "$(configuration)"`), name the variable in `variables`.
- What each successful run leaves is kept in `.loom/incremental.json` under the working
  directory; add `.loom/` to `.gitignore`. A failed or cancelled run removes the target's entry.
- `--force` runs incremental targets anyway, and still records them. `--step` runs part of a
  target, so it neither skips nor records.
- If the outputs match no files after a run, Loom warns and the target always runs.
- `--dry-run` shows an up-to-date target as `(up to date: skipped)`. It can't see files a
  dependency would produce, so it may list a target that a real run would then skip.

In this repo, `transform` and `package` are incremental: run `dotnet run workflow.loom.cs`
twice and the second run skips both.

### Defining your own task inline

Any `ITask` can be declared in the same file as the workflow that uses it:

```csharp
sealed class ArchiveTask : ITask
{
    public string Name => "archive";

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var directory = context.GetRequiredInput("directory");
        var destination = context.GetRequiredInput("destination");
        System.IO.Compression.ZipFile.CreateFromDirectory(directory, destination);
        return Task.CompletedTask;
    }
}
```

Promote it to `Loom.Tasks` only once it's actually reused across projects. To give it
typed options like the built-in tasks, use `InputString` (text, expanded when the step
runs), `bool?`, `int?` and `IReadOnlyList<InputString>?` properties, and read each through
`TaskOptions`, which also rejects inputs the task doesn't have:

```csharp
public InputString Directory { get; init; }

public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
{
    var options = new TaskOptions(context, "directory", "destination");   // every input name it accepts
    var directory = options.GetRequired("directory", Directory);
    ...
}
```

### Two ways to transform config: `transform-config` vs. `render-template`

- **`transform-config`** does a structural JSON overlay-merge (`source` + `overlay` ->
  `output`, nested objects merge, everything else - arrays included - is replaced by the
  overlay). Keys match ignoring case. `output` is required: writing over `source` would
  leave one environment's values behind when you switch to another. Best when
  the file is JSON and the per-environment change is "only override these few keys" —
  `appsettings.json` / `local.settings.json`.

  `overlay` is a list (`Overlays` in C#), merged in order, so a later file wins over an earlier
  one: the environment's settings, then a developer's own. `optionalOverlays` skips one that
  isn't there instead of failing, and the log says so. `keyPaths` reads an overlay key such as
  `"Logging:LogLevel:Default"` as a path into nested objects, as ASP.NET Core does; it's off by
  default, since keys such as URLs can hold a colon.

  ```csharp
  .Step("Settings for $(environment)", new TransformConfigTask
  {
      Source = "src/MyApp/appsettings.json",
      Overlays = ["src/MyApp/appsettings.$(environment).json", "src/MyApp/appsettings.local.json"],
      OptionalOverlays = true,   // appsettings.local.json is only on a developer's machine
      KeyPaths = true,           // { "Logging:LogLevel:Default": "Debug" } in an overlay
      Output = "dist/appsettings.json",
  })
  ```
- **`render-template`** renders a [Scriban](https://github.com/scriban/scriban) template
  (`{{ variable }}`, `{{ if }}`/`{{ else }}`, `{{ for }}` loops, string/array functions)
  against every variable the workflow knows about — every `.WithVariable(...)` default and
  every `--environment`/`--set` override, whatever the file's format (XML, YAML, `.env`,
  anything text-based). Use it when the shape of the output actually needs to change
  per-environment, not just a handful of values. A variable the template uses but the workflow
  doesn't define is an error; set `AllowUndefined = true` to render it as empty text.

  `workflow.loom.cs`'s `transform` target renders `samples/web.config.scriban` — a
  `web.config` with a conditional (`EnableDebug` on everywhere except `production`) and a
  loop over `allowed_hosts` (a comma-separated variable, split with Scriban's
  `string.split`) to emit one `<add>` element per allowed host:

  ```xml
  <add key="Environment" value="{{ environment }}" />
  {{ if environment == "production" }}
  <add key="EnableDebug" value="false" />
  {{ else }}
  <add key="EnableDebug" value="true" />
  {{ end }}
  ...
  {{ for host in allowed_hosts | string.split ',' }}
  <add name="Access-Control-Allow-Origin" value="{{ host }}" />
  {{ end }}
  ```

  Both `transform-config` and `render-template` still respect Loom's own `$(name)` token
  expansion on their `Template`/`Source`/`Overlay`/`Output` *paths* (e.g.
  `dist/web.$(environment).config`) — only the template's own *content* uses Scriban's
  `{{ }}` syntax.

### .NET: restore, build, test, pack, publish and push

`Loom.Tasks.DotNet` wraps the `dotnet` commands a pipeline usually runs, in order:

```csharp
.Target("package", t => t
    .Step("Restore", new DotNetRestoreTask { Project = "MyApp.slnx", LockedMode = true })
    .Step("Build", new DotNetBuildTask { Project = "MyApp.slnx", NoRestore = true })
    .Step("Pack", new DotNetPackTask
    {
        Project = "src/MyLib/MyLib.csproj",
        Output = "artifacts",
        Version = "$(version)",       // -p:Version=...
        NoBuild = true,
    })
    .Step("Publish", new DotNetPublishTask
    {
        Project = "src/MyApp/MyApp.csproj",
        Output = "artifacts/app",
        Runtime = "linux-x64",
        SelfContained = false,        // unset leaves it to the project
        NoBuild = true,
    })
    .Step("Push", new NuGetPushTask
    {
        Packages = ["artifacts/*.nupkg"],
        Source = "https://api.nuget.org/v3/index.json",
        ApiKey = "$(nuget_api_key)",  // declare it with .WithSecret(...) so it's redacted
        SkipDuplicate = true,
    }))
```

`Configuration` defaults to `Release` throughout. `nuget-push` requires `Source`, so a missing
setting never pushes to nuget.org by accident; Loom expands the wildcards in `Packages` itself
(absolute paths work too), and a pattern that matches nothing fails the step.

**Pushing to an Azure Artifacts feed from Azure Pipelines.** Azure Artifacts doesn't use the API
key: it signs in through the Azure Artifacts credential provider, which Microsoft's
`NuGetAuthenticate@1` task installs and sets up with the pipeline's own token. Run it before the
step that runs Loom, and every `dotnet` command after it, `nuget-push` and `dotnet-restore`
included, can reach the organization's feeds. The token never passes through Loom, so there is
nothing to map or redact. `ApiKey` still has to be given, but any text will do:

```csharp
.WithParameter("feed", "The Azure Artifacts feed's NuGet URL")
.Target("push", t => t
    .Requires("feed")
    .Step("Push to Azure Artifacts", new NuGetPushTask
    {
        Packages = ["artifacts/packages/*.nupkg"],
        Source = "$(feed)",
        ApiKey = "az",          // required, but Azure Artifacts ignores it
        SkipDuplicate = true,   // a re-run doesn't fail on versions already pushed
    }))
```

```yaml
steps:
  - task: NuGetAuthenticate@1
  - script: >-
      dotnet run workflow.loom.cs -- --target push
      --set feed=https://pkgs.dev.azure.com/my-org/my-project/_packaging/my-feed/nuget/v3/index.json
```

The pipeline's identity, the project's *Build Service* account, needs the **Feed Publisher
(Contributor)** role in the feed's settings under *Permissions*; with only *Feed Reader* the push
fails with a 403. A feed in another organization needs a service connection:
`NuGetAuthenticate@1`'s `nuGetServiceConnections` input. A feed scoped to the organization has no
project in its URL (`https://pkgs.dev.azure.com/my-org/_packaging/my-feed/nuget/v3/index.json`).

Every `dotnet` task sets `DOTNET_NOLOGO=1`, so the first-run banner stays out of the log. A value
already in the environment, or one in the step's `EnvironmentVariables`, takes precedence.

**`dotnet-test`** can write results files and collect coverage for the CI system to pick up:

```csharp
.Step("Test", new DotNetTestTask
{
    Projects = ["tests/MyApp.Tests/MyApp.Tests.csproj"],
    NoBuild = true,
    Loggers = ["trx"],                    // one --logger each
    ResultsDirectory = "artifacts/test-results",
    Collect = ["XPlat Code Coverage"],    // one --collect each; needs coverlet.collector in the test project
    Framework = "net10.0",                // optional
})
```

`PublishResults = true` (`"publishResults": true`) publishes the results to the CI system, failed
or not, so you don't need a separate step to do it:

```csharp
.Step("Unit tests", new DotNetTestTask { Projects = ["tests/A.Tests/A.Tests.csproj", "tests/B.Tests/B.Tests.csproj"], PublishResults = true })
```

- In **Azure Pipelines**, each project's results appear in the run's **Tests** tab, as a test run
  named after the step (and the project, when there are several), as Microsoft's
  `PublishTestResults@2` task would publish them.
- In **Azure Pipelines** and **GitHub Actions**, each project gets a table of passed, failed and
  skipped tests on the run's summary (the Extensions tab in Azure Pipelines), naming up to 20
  failed tests. GitHub Actions has no Tests tab, so there this is where the results go.
- Everywhere, including your own machine, the log gets a line per project such as
  `Tests in 'tests/A.Tests/A.Tests.csproj': 120 passed, 2 failed, 3 skipped (125 in all).`

It adds a `trx` logger unless one is given, and writes results to `ResultsDirectory`, by default
a folder per project under `TestResults` (add `TestResults/` to `.gitignore`). A project's results
are the `.trx` files that are new in its folder after it runs, so give `dotnet-test` steps that
run at the same time folders of their own if you set `ResultsDirectory`; the default already does.
This works with the VSTest runner, which `dotnet test` uses unless the solution opts in to
Microsoft.Testing.Platform.

`PublishCoverage = true` (`"publishCoverage": true`) does the same for code coverage, and
`MinimumCoverage` makes it a gate:

```csharp
.Step("Unit tests", new DotNetTestTask
{
    Projects = ["tests/A.Tests/A.Tests.csproj", "tests/B.Tests/B.Tests.csproj"],
    PublishResults = true,
    PublishCoverage = true,
    MinimumCoverage = "80",               // optional: fail below 80% of lines; implies PublishCoverage
})
```

- It collects coverage with Coverlet's `XPlat Code Coverage`, which needs the `coverlet.collector`
  package in each test project (the `dotnet new` test templates include it). To use Microsoft's
  collector instead, which comes with `Microsoft.NET.Test.Sdk`, set
  `Collect = ["Code Coverage;Format=cobertura"]`; it counts the test assemblies too.
- Every project's Cobertura files are merged, line by line, into one report, `CoverageReport`
  (by default `coverage.cobertura.xml` in `ResultsDirectory`, or for one project in its own
  results folder). Two test projects that both run a line count it once, covered if either did.
- In **Azure Pipelines**, the report goes to the run's **Code Coverage** tab and summary
  (`##vso[codecoverage.publish]`). A job shows one coverage report, the last one published, so
  test every project in one `dotnet-test` step, or Loom warns that a second report replaced the
  first. For coverage per file and line, point `PublishCodeCoverageResults@2` at the report.
- In **Azure Pipelines** and **GitHub Actions**, the run's summary (the Extensions tab in Azure
  Pipelines) gets a table of line and branch coverage per assembly, with the total.
- Everywhere, the log gets a line such as
  `Coverage: 85.2% of lines (1234 of 1448), 70.1% of branches (310 of 442).` Percentages are
  rounded down, so 100% means every line.
- With `MinimumCoverage`, line coverage below it fails the step after the report is published, as
  does collecting no coverage at all. Failing tests are still the step's failure first.

**`dotnet-format`** with `VerifyNoChanges = true` is a formatting gate: it changes nothing, and
fails with "some files aren't formatted" when `dotnet format` would. Without it, it formats the
files. `Severity` (`error`, `warn` or `info`) sets which analyzer diagnostics to fix.

```csharp
.Step("Check formatting", new DotNetFormatTask { Project = "MyApp.slnx", VerifyNoChanges = true })
```

**`dotnet-tool-restore`** restores the local tools in `.config/dotnet-tools.json` (or the
manifest given in `ToolManifest`), before a step that runs one with `exec`.

### Files: copy, delete, clean and zip

These take glob patterns relative to `From` (default: the working directory): `*` matches
within a folder, `**` across folders, `{js,ts}` either, and a pattern starting with `!` excludes.

```csharp
.Step("Clean output", new CleanDirectoryTask { Directories = ["dist", "artifacts"] })
.Step("Copy config", new CopyFilesTask { From = "src/MyApp", Files = ["**/*.json", "!**/bin/**"], To = "dist" })
.Step("Remove PDBs", new DeleteFilesTask { From = "dist", Files = ["**/*.pdb"] })
.Step("Zip", new ZipTask { From = "dist", Output = "artifacts/myapp-$(version).zip" })
```

- **`clean-directory`** empties each directory and creates any that are missing. It refuses a
  drive root, the working directory and its parents, and checks every directory before
  touching any. A link inside is removed without following it.
- **`copy-files`** keeps the folder structure under `From`, or drops it with
  `Flatten = true` (two files with the same name are then an error). Existing files are
  replaced unless `Overwrite = false`.
- **`delete-files`** needs at least one include pattern, so it never deletes everything by
  default; matching nothing is fine.
- **`zip`** writes to a temporary file and moves it into place, so a failure never leaves a
  half-written zip; it replaces an existing one.

`copy-files` and `zip` fail when nothing matches, since that's almost always a wrong path.
For your own tasks or inline steps, `FileGlob.Match(directory, patterns)` does the matching.

**`replace-in-file`** replaces text in every file matching `Files`, e.g. to stamp a version
into a file that isn't a config overlay or a template:

```csharp
.Step("Stamp version", new ReplaceInFileTask { Files = ["src/**/AssemblyInfo.cs"], Find = "0.0.0", Replace = "$(version)" })
.Step("Set image tag", new ReplaceInFileTask
{
    Files = ["deploy/values.yaml"],
    Find = @"tag: .*",                // with Regex = true, $1 etc. in Replace refer to groups
    Replace = "tag: $(version)",
    Regex = true,
})
```

`Find` is plain text unless `Regex = true`. A file keeps its encoding, including a byte
order mark or the lack of one. The step fails if nothing was replaced in any file, unless
`FailIfNotFound = false`.

**`xml-peek`** reads one value from an XML file by XPath into a variable, and **`xml-poke`**
sets one, e.g. the version in `Directory.Build.props` or a setting in `web.config`:

```csharp
.Step("Read version", new XmlPeekTask { File = "Directory.Build.props", XPath = "/Project/PropertyGroup/Version", Variable = "version" })
.Step("Set mode", new XmlPokeTask
{
    File = "dist/web.config",
    XPath = "//appSettings/add[@key='Mode']/@value",
    Value = "$(environment)",
})
```

`xml-peek` can select an element (its text), an attribute, or compute a value such as
`count(...)`. It fails when the XPath matches more than one node, so a second `<Version>`
doesn't go unnoticed, and when it matches none, unless `Default` gives a value to use instead.
If `Variable` is a secret, the value isn't logged.

`xml-poke` sets every node the XPath matches: an element's content is replaced by the text,
an attribute gets it as its value. `Value` may be empty, which empties the nodes. The file
keeps its whitespace, line endings, encoding and byte order mark. It fails when nothing
matches, unless `FailIfNotFound = false`.

For a file with XML namespaces, such as an old-style `.csproj`, map a prefix in `Namespaces`
and use it in the XPath, even for the default namespace:
`Namespaces = ["m=http://schemas.microsoft.com/developer/msbuild/2003"]`, `XPath = "//m:Version"`.
Both tasks refuse a file with a DTD (`<!DOCTYPE ...>`), so a file can't make them fetch a URL
or expand entities.

**`json-peek`** and **`json-poke`** do the same for a JSON file, such as `package.json` or
`appsettings.json`, by a path:

```csharp
.Step("Read version", new JsonPeekTask { File = "package.json", Path = "version", Variable = "version" })
.Step("Set log level", new JsonPokeTask { File = "dist/appsettings.json", Path = "Logging.LogLevel.Default", Value = "Warning" })
```

A path is property names separated by dots, with `[0]` for an array item and `['name']` for a
name containing a dot or bracket: `Logging.LogLevel['Microsoft.AspNetCore']`. A leading `$` is
allowed. When no key matches exactly, a single key differing only in case does, as in ASP.NET
Core configuration. Comments and trailing commas in the file are allowed.

`json-peek` stores a string without its quotes, and anything else (a number, `true`, `null`,
an object or array) as its JSON text. It fails when the path matches nothing, unless `Default`
gives a value to use instead.

`json-poke` changes only the value's own text, so comments, indentation and the rest of the
file stay as they were. A number or `true`/`false` stays one when the new value is one too
(`Port` set to `"9090"` stays `9090`); anything else is written as a string. With
`AsJson = true`, `Value` is written as JSON, to set an object, an array or `null`. It fails when
the path matches nothing, unless `FailIfNotFound = false`; it doesn't add missing keys (for that,
use `transform-config`).

**`unzip`** extracts a `.zip`, `.tar.gz`/`.tgz` or `.tar` archive, for example a tool
downloaded by an earlier step:

```csharp
.Step("Unpack tools", new UnzipTask { Archive = "downloads/tools.tar.gz", To = "tools" })
```

Existing files are replaced unless `Overwrite = false`, which makes one an error. An entry
that would land outside `To` (`../evil`) fails the step.

### Git: clone, checkout, commit info, versions, tag and push

**`git-clone`** (from `Loom.Tasks.Git`) runs `git clone`:

```csharp
.Step("Clone dependency", new GitCloneTask
{
    Repository = "https://github.com/example/dependency.git",  // required
    Destination = "dist/dependency",   // optional; git infers a name from the URL if omitted
    Branch = "release/2.0",            // optional
    Depth = 1,                         // optional shallow clone
    Submodules = true,                 // optional, default false
})
```

**`git-checkout`** switches an already-cloned repo to a different ref, or creates a new
local branch off the current one:

```csharp
.Step("Switch branch", new GitCheckoutTask
{
    Directory = "dist/dependency",   // optional, default "." (the workflow's own working directory)
    Ref = "main",                    // required: a branch, tag, or commit
    CreateBranch = true,             // optional, default false - git checkout -b
})
```

`workflow.loom.cs` wires both up as a standalone `git` target (`--target git`, not part of
`all`, since it needs network access to a real remote) that clones a small public demo
repo and creates a local branch off it.

**`git-info`** sets variables describing the current commit, for versions, image tags and labels:

| Variable | Value |
|---|---|
| `git_commit` | the full commit SHA |
| `git_short_commit` | the abbreviated SHA |
| `git_branch` | the branch; empty for a detached HEAD outside CI |
| `git_tag` | a tag on this commit, preferring the highest release tag (`v` and a digit, like `v1.2.3`); empty if none |
| `git_version` | that tag without its `v` (`v1.2.3` gives `1.2.3`); empty if it isn't a release tag (`vscode-v1.0.0` isn't) |
| `git_dirty` | `true` when there are uncommitted changes, else `false` |

```csharp
.Step("Read git info", new GitInfoTask())   // Directory, TagPrefix ("v") and VariablePrefix ("git_") are optional
.Step("Build image", new DockerBuildTask { Tags = ["myapp:$(git_short_commit)"] })
```

CI usually checks out a commit rather than a branch, so `git-info` then takes the branch, and a
tag a shallow clone can't see, from GitHub Actions' or Azure Pipelines' own variables. A
variable given with `--set` isn't overwritten: `--set git_version=1.2.3-rc1` picks a version by
hand.

**`git-version`** works out a version for any commit, not only a tagged one, from the nearest
release tag, so builds between releases get versions that sort correctly:

| The commit | `build_version` |
|---|---|
| tagged `v1.2.0` | `1.2.0` |
| 3 commits after `v1.2.0` | `1.2.1-alpha.3` |
| 2 commits after `v2.0.0-rc.1` | `2.0.0-rc.1.2` |
| no `v` tag before it, 5 commits in all | `0.0.1-alpha.5` |

```csharp
.Step("Version", new GitVersionTask
{
    Increment = "minor",                  // optional: patch (default), minor, major or conventional (below); 1.2.0 then gives 1.3.0-alpha.3
    PrereleaseLabel = "preview",          // optional, default alpha
    BuildMetadata = "$(build_number)",    // optional: 1.3.0-preview.3+42
})
.Step("Pack", new DotNetPackTask { Project = "MyApp.slnx", Version = "$(build_version)" })
```

It sets `build_version`, `build_version_core` (just `1.3.0`, e.g. for an assembly version),
`build_prerelease` (`preview.3`, empty for a release), `build_height` (commits since the tag) and
`build_tag` (the tag it started from, empty if none); `VariablePrefix` changes `build_`.
`TagPrefix` (default `v`) picks which tags count, so `vscode-v0.1.0` doesn't; the nearest
matching tag must be a version such as `v1.2.0`, `v1.2` or `v1.2.0-rc.1`. When a commit has
several, the highest wins, a release over its pre-releases.

The commit count needs the history, so a shallow clone is an error unless `AllowShallow = true`;
in GitHub Actions, check out with `fetch-depth: 0`. A variable given with `--set` isn't
overwritten. `git-info`'s `git_version` is still the tag's version alone, empty between releases.
`workflow.loom.cs`'s `pack` target versions Loom's own packages with `git-version`.

**Versions from commit messages.** With `Increment = "conventional"`, the messages of the commits since
the tag decide, if they're [conventional commits](#commit-messages):

| Since `v1.2.0` | The version |
|---|---|
| `fix: ...`, or any other message | `1.2.1-alpha.N` |
| a `feat: ...` | `1.3.0-alpha.N` |
| a breaking change: `feat!: ...`, or `BREAKING CHANGE: ...` at the start of a line in the body | `2.0.0-alpha.N` |

Before 1.0.0 a breaking change bumps the minor version, so going to 1.0.0 stays your decision. After
a pre-release tag such as `v2.0.0-rc.1` the messages don't matter: the next is `2.0.0-rc.1.1`. A pull
request squashed with its title as the message counts by its title.

**A version for each project in a repository.** Give each one its own tags with `TagPrefix`, and say
which files it's about, so a commit to the front end doesn't change the API's version:

```csharp
.Target("release-api", t => t
    .Step("Version", new GitVersionTask
    {
        TagPrefix = "api/v",                   // api/v1.4.0
        Projects = ["src/Api/Api.csproj"],     // its folder, and those of the projects it references
        Paths = ["Directory.Build.props"],     // optional: these files count as well
        Increment = "conventional",
        VariablePrefix = "api_",
    })
    .Step("Tag", new GitTagTask { Tag = "api/v$(api_version_core)" }, when: ctx => ctx.Variables["api_height"] != "0")
    .Step("Push the tag", new GitPushTask { Refs = ["api/v$(api_version_core)"] }, when: ctx => ctx.Variables["api_height"] != "0"))
```

```json
{ "task": "git-version", "inputs": { "tagPrefix": "web/v", "paths": ["apps/web/**", "!**/*.md"], "increment": "conventional" } }
```

- `Paths` and `Projects` work as a target's [`.Paths(...)` and `.Project(...)`](#running-only-what-a-change-affects---affected-since-and---affected-files)
  do, relative to the workflow's working directory. With both, either counts. `git-version` doesn't use its target's own.
- When no commit since the tag changes those files, the version is the tag's, and `build_height` is `0`.
- A merge doesn't count, but the commits it brings in do.

**`git-tag`** and **`git-push`** make and push a release tag:

```csharp
.Step("Tag", new GitTagTask { Tag = "v$(version)", Message = "Release $(version)" })   // Message makes an annotated tag
.Step("Push tag", new GitPushTask { Refs = ["v$(version)"] })                         // Remote defaults to origin
```

`git-tag` also takes `Commit` (default `HEAD`) and `Force`; an existing tag is an error without
`Force`. An annotated tag needs `user.name` and `user.email` set in git. `git-push` also takes
`Tags` (`--tags`) and `ForceWithLease`. Both use git's own credentials: a credential helper, or
the token CI checked out with.

### Commit messages

**`commit-message`** checks that commit messages are [conventional commits](https://www.conventionalcommits.org):
`feat: add paging`, `fix(api): stop at the last page`, or `feat(api)!: drop v1` for a breaking change.
In a `commit-msg` hook it checks the message being committed. Anywhere else it checks the commits
since `Since`, so the same target does both:

```csharp
.Target("commit-message", t => t
    .Step("Commit message", new CommitMessageTask
    {
        Since = "origin/main",      // outside a hook, the commits that aren't in this branch, tag or commit
        Scopes = ["api", "web"],    // optional, default any; feat(api,web) is about both
        RequireScope = true,        // optional, default false
        MaxLength = 72,             // optional, default 100: the first line's characters
    }))
.Hook("commit-msg", "commit-message")
```

```json
"hooks": { "commit-msg": { "targets": ["commit-message"] } },
"targets": {
  "commit-message": {
    "steps": [ { "task": "commit-message", "inputs": { "since": "origin/main", "scopes": ["api", "web"] } } ]
  }
}
```

Run the target in a pull request's build too (`--target commit-message`), since `git commit --no-verify`
skips the hook. That needs the history: in GitHub Actions, check out with `fetch-depth: 0`.

- `Types` replaces the types allowed: `build`, `chore`, `ci`, `docs`, `feat`, `fix`, `perf`,
  `refactor`, `revert`, `style` and `test`. Types and scopes can be in any case.
- Merges, reverts, and `fixup!`, `squash!` and `amend!` commits pass, with the messages git gives them.
- When the hook stops a commit, git still has the message: `git commit --edit --file=.git/COMMIT_EDITMSG`
  opens it to correct.

### Updating the changelog from commits

**`changelog-update`** adds the [conventional commits](#commit-messages) since the last release to the
changelog's `## Unreleased` section, making the section, or the file, if it isn't there:

```markdown
## Unreleased

### Breaking changes

- **api:** drop v1
  Use v2, which has the same calls.

### Added

- **api:** add paging
```

- `feat` goes under Added, `fix` under Fixed and `perf` under Changed. `Sections` replaces those, e.g.
  `["feat=Features", "fix=Bug fixes"]`. A breaking change of any type is always listed, with what its
  message says after `BREAKING CHANGE:`. Other commits are left out, and the log says how many.
- Edit the entries as you like. A comment above the section, which Markdown doesn't show, says which
  commit it was updated at, so running it again adds only newer commits, and one you reworded or
  deleted doesn't come back. If that commit is gone, because a pull request was squashed for
  example, it warns you and goes back to the last release, skipping entries that are still there word for word.
- A commit that changes the changelog itself is left out: whoever made it has written its entry.
- A commit and the one that reverts it are both left out.
- It sets `changelog_added` to the number of entries added, and leaves the file alone if there are none.
- For a project in a repository with several, give it a `File`, a `TagPrefix`, and `Paths` or
  `Projects`, as for [`git-version`](#git-clone-checkout-commit-info-versions-tag-and-push).

With `git-version`, that's a release from the commits alone:

```csharp
.Target("prepare-release", t => t
    .Step("Version", new GitVersionTask { Increment = "conventional" })
    .Step("Changelog", new ChangelogUpdateTask())
    .Step("Name the release", new ReplaceInFileTask
    {
        Files = ["CHANGELOG.md"],
        Find = "## Unreleased",
        Replace = "## $(build_version_core)",
    })
    .Step("Commit", new ExecTask { Command = "git", Arguments = ["commit", "-m", "chore: release $(build_version_core)", "CHANGELOG.md"] })
    .Step("Tag", new GitTagTask { Tag = "v$(build_version_core)" }))
```

If no commit is worth an entry, there's no section to name, so the run fails before anything is tagged.
To look over the changelog before releasing, run `changelog-update` in a target of its own first.

### Release notes from the changelog

**`release-notes`** reads one version's section from a changelog written in the
[Keep a Changelog](https://keepachangelog.com) style, and sets three variables:

| Variable | Value |
|---|---|
| `release_version` | the version, without a leading `v` |
| `release_date` | its date (`YYYY-MM-DD`), or empty when the heading has none |
| `release_notes` | the section's text, without the heading or blank lines around it |

```csharp
.Step("Read git info", new GitInfoTask())
.Step("Release notes", new ReleaseNotesTask { Version = "$(git_version)", NotesFile = "artifacts/notes.md" })
.Step("GitHub release", new ExecTask { Command = "gh", Arguments = ["release", "create", "v$(release_version)", "--notes-file", "artifacts/notes.md"] })
```

Without `Version` (or when it's empty, as `$(git_version)` is on an untagged commit) it reads the
latest released version. With one, the step fails when the changelog has no section for it, so
a tagged release can't go out without its notes; a leading `v` is ignored, and `Unreleased`
reads that section. `File` defaults to `CHANGELOG.md`, `VariablePrefix` to `release_`, and
`NotesFile` writes the notes to a file as well, for tools that read them from one.

A section starts at a level-two heading such as `## 1.2.3`, `## [1.2.3] - 2024-01-31` or
`## v1.2.3 (2024-01-31)`, and runs to the next level-one or level-two heading; `### Added` and
other subheadings are part of the notes. Headings inside code blocks don't count, and the link
definitions at the end of a Keep a Changelog file aren't part of the last section. As with
`git-info`, a variable given with `--set` isn't overwritten.

### GitHub releases

**`github-release`** (from `Loom.Tasks.GitHub`) creates a GitHub release for a tag and uploads
files to it as assets, through GitHub's REST API:

```csharp
.Step("Read git info", new GitInfoTask())
.Step("Release notes", new ReleaseNotesTask { Version = "$(git_version)" })
.Step("GitHub release", new GitHubReleaseTask
{
    Tag = "v$(release_version)",
    Notes = "$(release_notes)",          // or NotesFile; GenerateNotes = true has GitHub add its own
    From = "artifacts",
    Files = ["*.zip", "*.nupkg"],        // each asset is named by its file name
    Prerelease = false,                  // and Draft; Title defaults to the tag
    CaptureUrlAs = "release_url",
})
```

In GitHub Actions, `Repository` (`owner/name`), `Token` and `ApiUrl` default to the run's own:
`GITHUB_REPOSITORY`, the `GITHUB_TOKEN` environment variable (then `GH_TOKEN`), and
`GITHUB_API_URL`, so GitHub Enterprise Server works too. The job needs
`permissions: contents: write`, and `GITHUB_TOKEN: ${{ secrets.GITHUB_TOKEN }}` in the step's
`env`. Elsewhere, give `Repository`, and `Token` as a secret: `Token = "$(github_token)"`.

GitHub creates the tag when it doesn't exist yet, at `Target` (a commit or branch; by default the
repository's default branch). Everything is checked before anything is sent: the inputs, that
`Files` match something, and that no two assets share a name. A release that already exists for
the tag is an error, unless `AllowExisting = true`, which updates it (title, notes, and `Draft` and
`Prerelease` when given) and replaces assets with the same names, so a run that failed partway
can be run again. An error from GitHub is quoted in the step's failure, with a hint when it's
about the token or its permissions.

### Azure: sign in as a service principal, push to Azure Container Registry, and read Key Vault secrets

The tasks in `Loom.Tasks.Azure` run the [Azure CLI](https://learn.microsoft.com/cli/azure/),
`az`, which must be installed (Microsoft-hosted Azure Pipelines and GitHub Actions agents have it).

**`acr-login`** logs Docker in to an Azure Container Registry as whoever `az` is signed in as, so
no registry password is stored anywhere. It asks `az acr login --expose-token` for a short-lived
token (about three hours) and passes it to `docker login` on standard input; the token never
reaches the log or a command line. `docker-build` and `docker-push` then work against the registry:

```csharp
.Step("Log in to ACR", new AcrLoginTask { Registry = "myregistry" })   // or myregistry.azurecr.io
.Step("Build", new DockerBuildTask { Tags = ["myregistry.azurecr.io/myapp:$(build_version)"] })
.Step("Push", new DockerPushTask { Tags = ["myregistry.azurecr.io/myapp:$(build_version)"] })
```

The identity needs the `AcrPush` role on the registry (`AcrPull` to pull only).

**`acr-build`** builds the image in the registry instead (`az acr build`): it uploads the build
context (honouring `.dockerignore`), ACR runs the build and pushes the image, and the build's log
is streamed into the step's. The agent needs no Docker daemon and no `acr-login`, so it works on
a hosted agent without Docker, or in a container. It takes `Tags`, `Dockerfile`, `Context`,
`Target`, `Platform`, `BuildArgs` and `NoCache` as `docker-build` does; a tag may start with the
registry's login server or leave it out. `SecretBuildArgs` keeps a value out of ACR's build log,
and `NoPush = true` only checks that the image builds, for example on a pull request:

```csharp
.Step("Build in ACR", new AcrBuildTask
{
    Registry = "myregistry",
    Tags = ["myapp:$(build_version)", "myapp:latest"],
    BuildArgs = ["VERSION=$(build_version)"],
    SecretBuildArgs = ["NUGET_TOKEN=$(nuget_token)"],
})
```

The identity needs permission to run ACR tasks on the registry as well as push, such as the
`Contributor` role on it; `AcrPush` alone isn't enough.

**`acr-clean-tags`** deletes old tags, so a registry that gets an image from every build doesn't
fill up. In each repository the newest `Keep` tags always stay. Of the rest, a tag goes when it's
older than `OlderThanDays` (if given) and matches none of `KeepTags`, patterns where `*` is any
text and `?` one character. One of `Keep` and `OlderThanDays` is required, so a forgotten setting
can't empty a repository. Run it with `DryRun = true` first: it lists what would go and changes
nothing.

```csharp
.Step("Clean up old images", new AcrCleanTagsTask
{
    Registry = "myregistry",
    Repositories = ["myapp", "myapp-worker"],
    Keep = 20,
    OlderThanDays = 30,
    KeepTags = ["latest", "v*"],
    DeleteImages = true,
})
```

By default only the tags are removed (`az acr repository untag`) and the images stay in the
registry, untagged. `DeleteImages = true` deletes an image whose tags are all going, which frees
its storage; an image that still has a tag being kept, such as `latest` on the newest build, is
never deleted. It needs the `AcrPull` role on the registry to list tags, and `AcrDelete` to remove
tags or images.

**`azure-login`** signs `az` in as a service principal, such as a build SPN, with exactly one
credential: `ClientSecret`, `CertificateFile` (a PEM file with the private key), `FederatedToken`
(an OIDC token for workload identity federation) or `FederatedTokenFile`. A secret or token never
goes on a command line: it is written to a temporary file only you can read, handed to `az` as
`@file`, and deleted straight after. `Subscription` makes a subscription current afterwards, and
`AllowNoSubscriptions = true` lets in an SPN that can see none, for example one that may only push
to a registry.

```csharp
new Workflow("MyApp")
    .WithParameter("spn_client_id", fromEnvironment: "SPN_CLIENT_ID")
    .WithParameter("spn_tenant_id", fromEnvironment: "SPN_TENANT_ID")
    .WithParameter("spn_secret", fromEnvironment: "SPN_SECRET", secret: true)
    .Target("push", t => t
        .Step("Sign in to Azure", new AzureLoginTask
        {
            ClientId = "$(spn_client_id)",
            TenantId = "$(spn_tenant_id)",
            ClientSecret = "$(spn_secret)",
        })
        .Step("Log in to ACR", new AcrLoginTask { Registry = "myregistry" })
        .Step(...))
```

[samples/azure-devops](samples/azure-devops/README.md) puts these together in a working pipeline.

Which to use in Azure Pipelines:

- **Run Loom inside an `AzureCLI@2` step** with your service connection: `az` is already signed
  in as its SPN, so skip `azure-login` and use `acr-login` straight away. This is the simplest,
  and it works with workload identity federation without handling a token yourself.

  ```yaml
  - task: AzureCLI@2
    inputs:
      azureSubscription: my-build-service-connection
      scriptType: bash
      scriptLocation: inlineScript
      inlineScript: dotnet run workflow.loom.cs -- --target push
  ```

- **Run Loom from a plain `script` step**, or on a machine of your own as the build SPN: use
  `azure-login`. A pipeline secret variable isn't in a script's environment unless you map it, so
  map it in the step's `env` (for example `SPN_SECRET: $(spnSecret)`) and read it with a
  `fromEnvironment` parameter as above.

`az` keeps its sign-in in its profile (`~/.azure`), so `azure-login` replaces any sign-in already
there. On your own machine, or a self-hosted agent shared between pipelines, keep the build's
sign-in apart with a folder of its own, `EnvironmentVariables = ["AZURE_CONFIG_DIR=/full/path/to/folder"]`, giving
the same to the other Azure tasks (or set `AZURE_CONFIG_DIR` for the whole run). `az`'s error is quoted in
the step's failure; its normal output is kept out of the log, since it can hold a token (`acr-build`'s
build log is the exception: it holds no token, and it's what you need to see).

**`azure-keyvault-secret`** reads a secret from Azure Key Vault into a variable, as whoever `az`
is signed in as. The variable is made a secret whether or not the workflow declared it, so the
value is redacted wherever Loom logs from before it is set, and it never reaches the log or a
command line. `Variable` defaults to the secret's name; `Version` reads an older version; `Vault`
is the vault's name, or its URL (`https://my-vault.vault.azure.net`), which a vault outside the
public Azure cloud needs. A line-broken secret such as a PEM key is kept exactly.

```csharp
.Step("Sign in to Azure", new AzureLoginTask { ... })
.Step("Read the NuGet key", new KeyVaultSecretTask { Vault = "my-vault", SecretName = "nuget-api-key", Variable = "nuget_api_key" })
.Step("Push", new NuGetPushTask { ApiKey = "$(nuget_api_key)", ... })
```

```json
{ "task": "azure-keyvault-secret", "inputs": { "vault": "my-vault", "secret": "nuget-api-key", "variable": "nuget_api_key" } }
```

The identity needs to be allowed to read secrets: the `Key Vault Secrets User` role, or a `get`
secret access policy on a vault that uses access policies. A secret that's missing, or that the
identity may not read, fails the step with `az`'s own error. Because the variable is set by a
step, a later step's `$(nuget_api_key)` is fine in `--dry-run` too.

### Building a Docker image, and running tools that don't have a task yet

**`docker-build`** runs `docker build` with a familiar shape:

```csharp
.Step("Build image", new DockerBuildTask
{
    Dockerfile = "samples/Dockerfile",   // default: "Dockerfile"
    Context = "samples",                 // default: "."
    Tags = ["myapp:$(environment)", "myapp:latest"],           // required; one --tag each
    Target = "runtime",                  // optional multi-stage build target
    Platform = "linux/amd64",            // optional
    BuildArgs = ["APP_VERSION=$(environment)", "GIT_SHA=$(git_sha)"],   // optional KEY=VALUE items
    NoCache = true,                      // optional, default false
})
```

**Secrets during a build.** Don't pass a token in `BuildArgs`: build arguments are kept in the
image's history, where anyone who pulls the image can read them with `docker history`. Loom warns
when a build argument holds a secret's value. Use `Secrets` instead. Each item becomes one
`--secret`, and the Dockerfile mounts it only for the `RUN` that needs it:

```csharp
.WithParameter("nuget_token", fromEnvironment: "NUGET_TOKEN", secret: true)
// ...
.Step("Build image", new DockerBuildTask
{
    Tags = ["myapp:$(version)"],
    Secrets =
    [
        "id=nuget,value=$(nuget_token)",   // from a workflow variable or parameter
        "id=npmrc,src=.npmrc",             // from a file
        "id=github,env=GITHUB_TOKEN",      // from an environment variable docker can see
    ],
})
```

```dockerfile
# syntax=docker/dockerfile:1
RUN --mount=type=secret,id=nuget,env=NUGET_TOKEN \
    dotnet restore --configfile nuget.config
RUN --mount=type=secret,id=npmrc,target=/root/.npmrc npm ci
```

A `value=` secret reaches `docker` through an environment variable (`LOOM_SECRET_<ID>`, here
`LOOM_SECRET_NUGET`), never its command line, and is redacted from the log like any secret.
Everything after `value=` is the value, commas included, so put it last. `env=` and `src=` items
go to `docker` as they are. Secrets need BuildKit, which Docker uses by default (`docker buildx`
on older installs). A secret mounted with `env=` in the Dockerfile needs Dockerfile syntax 1.10
or later, which the `# syntax=docker/dockerfile:1` line picks up; without it, read the file at
`/run/secrets/<id>`.

**`docker-login`** signs in to a registry. The password goes to `docker` on standard input
(`--password-stdin`), never on its command line; make it a secret so it's also kept out of the log:

```csharp
.Step("Sign in", new DockerLoginTask
{
    Registry = "myregistry.azurecr.io",   // optional; default Docker Hub
    Username = "$(registry_user)",
    Password = "$(registry_password)",
})
```

**`docker-push`** pushes each tag:

```csharp
.Step("Push image", new DockerPushTask { Tags = ["myregistry.azurecr.io/myapp:$(version)"] })
```

**`exec`** is the escape hatch for anything else — helm, kubectl, az, a deploy script,
whatever doesn't have (or doesn't need) a dedicated task:

```csharp
.Step("Lint Helm chart", new ExecTask
{
    Command = "helm",
    Arguments = ["lint", "samples/chart", "--set", "image.tag=1.2.3 rc1"],   // one item per argument, passed as is
    WorkingDirectory = ".",
})
```

Each item of `Arguments` is passed as exactly one argument. The `arguments` *string input*
(JSON, or `.Input("arguments", "...")`) is instead split by `CommandLineTokenizer` the way a
shell would — spaces separate arguments, and a double-quoted segment keeps its spaces as a
single argument. Variables are substituted *after* splitting, so `$(message)` is always part
of a single argument whatever its value contains (an empty one becomes an empty argument).
On Windows, a bare command that isn't an `.exe` is also looked up on `PATH` as a `.cmd`/`.bat`
(`npm`, `az`, ...); arguments containing `"`, `%` or a line break are rejected for those,
because cmd.exe can't pass them through safely. `workingDirectory` is optional and
relative to the workflow's own working directory.
`CaptureStdoutAs` names a variable to store the trimmed output in (see
[A step can produce a variable](#a-step-can-produce-a-variable-for-later-steps)), and
`CaptureStderrAs` one for the trimmed standard error. `LogOutput = false` keeps the program's
output, both streams, out of the log, for a tool that prints something sensitive or a lot of
noise; capturing still works:

```csharp
// "java -version" prints to standard error.
.Step("Java version", new ExecTask { Command = "java", Arguments = ["-version"], CaptureStderrAs = "java_version" })

// Prints every setting, connection strings included.
.Step("Check app settings", new ExecTask
{
    Command = "az",
    Arguments = ["webapp", "config", "appsettings", "list", "--name", "my-app", "--resource-group", "my-rg"],
    LogOutput = false,
})
```

A variable is set only when the program succeeds; a failing step fails before anything is stored.

`StandardInput` is written to the program's standard input. Without it, the program gets
end-of-input straight away, so a prompt fails instead of waiting forever. Only exit code 0 is
success, unless `SuccessExitCodes` lists others; `CaptureExitCodeAs` stores the code in a variable:

```csharp
// "git diff --quiet" exits 1 when there are changes; that isn't a failure here.
.Step("Any changes?", new ExecTask
{
    Command = "git",
    Arguments = ["diff", "--quiet"],
    SuccessExitCodes = [0, 1],
    CaptureExitCodeAs = "diff_exit_code",
})
```

In JSON, `successExitCodes` is an array of numbers or a string like `"0, 1"`.

**`wait-for-http`** waits for a URL to answer, e.g. for a service started by an earlier step or
a deployment to come up:

```csharp
.Step("Wait for the API", new WaitForHttpTask
{
    Url = "http://localhost:8080/health",
    ExpectedStatus = [200],        // optional; default any 2xx
    Contains = "Healthy",          // optional: the body must contain it
    TimeoutSeconds = 120,          // optional, default 60
    IntervalSeconds = 2,           // optional, default 2
})
```

Until then, it retries refused connections, timeouts and other status codes, and fails with
the last problem when the time is up.

**`http-request`** sends one request and fails unless the status is the one expected: a Slack
or Teams webhook after a release, a call to a deployment API, a cache purge:

```csharp
.WithSecret("slack_webhook")
// ...
.Step("Tell Slack", new HttpRequestTask
{
    Url = "$(slack_webhook)",                                 // a webhook URL is a credential: keep it a secret
    Body = """{ "text": "Released $(release_version): $(release_url)" }""",
})
.Step("Start deployment", new HttpRequestTask
{
    Url = "https://deploy.example.com/api/deployments",
    Method = "PUT",                       // default POST with a body, GET without
    Headers = ["Authorization: Bearer $(deploy_token)"],
    BodyFile = "deploy/request.json",     // or Body; ContentType defaults to application/json
    ExpectedStatus = [201, 202],          // default any 2xx
    CaptureBodyAs = "deployment",         // and CaptureStatusAs
    TimeoutSeconds = 30,                  // default 100
})
```

A wrong status fails the step, quoting the start of the response, unless `CaptureBodyAs` is a
secret. The captured body and status are set before that check, so a later step can look at them
when the request step has `continueOnError`. An error about a header names it without quoting
its value; `Content-Type` goes in `ContentType`, not `Headers`. For a body built from variables,
`$(name)` values go in as they are, so a value containing `"` needs escaping for JSON; for
anything elaborate, write the body with `render-template` and send it with `BodyFile`.

**`docker-compose-up`** and **`docker-compose-down`** start and stop services for integration
tests. `up` runs detached and, by default, with `--wait`, so it returns once the services are
running and healthy. Put `down` in a finally step so the services stop even when the tests fail:

```csharp
.Target("integration", t => t
    .DependsOn("build")
    .Step("Start services", new DockerComposeUpTask
    {
        Files = ["tests/compose.yaml"],   // optional; one --file each
        ProjectName = "myapp-tests",     // optional
        Services = ["db"],               // optional; default all
        Build = true,                    // optional, default false
    })
    .Step("Integration tests", new DotNetTestTask { Projects = ["tests/MyApp.IntegrationTests"] })
    .Finally(f => f.Step("Stop services", new DockerComposeDownTask
    {
        Files = ["tests/compose.yaml"],
        ProjectName = "myapp-tests",
        Volumes = true,                  // optional: also remove named volumes
        RemoveOrphans = true,            // optional
    })))
```

`Wait = false` returns as soon as the containers are started. `docker build` and `docker compose`
write their progress to stderr; those tasks log it as information, not as warnings.

**`download-file`** downloads a file, for example a tool that isn't on the build machine. With
`Sha256`, the download fails unless the file has that hash, and nothing is written to `Output`:

```csharp
.Step("Download tool", new DownloadFileTask
{
    Url = "https://example.com/tool/1.4.0/tool-linux-x64.tar.gz",
    Output = "tools/tool.tar.gz",                // folders are created
    Sha256 = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08",   // optional
    Headers = ["Authorization: Bearer $(token)"],   // optional "Name: value" items
    Overwrite = true,                            // default true; false fails if the file exists
    TimeoutSeconds = 300,                        // default 300
})
```

The file is written next to `Output` first and moved into place only when it is complete and
its hash matches, so a failed download never leaves a partial file behind. Follow it with
`unzip` for an archive.

`workflow.loom.cs` has both wired up as standalone `docker` and `helm` targets (each
`--target docker` / `--target helm` only, not part of `all`, since not every machine
running this workflow has Docker or Helm installed) against `samples/Dockerfile` and the
Helm chart scaffolded at `samples/chart`. The docker step also passes `retries: 2`, since
pulling the base image is the one part of this workflow that depends on the network.

## The JSON project-file format (`*.loom.json`)

For teams that prefer a declarative, no-code pipeline description, the same tasks are
available through the `loom` CLI and a JSON file:

```json
{
  "name": "MyApp",
  "variables": { "environment": "dev", "connection_string": "Server=...;Password=...;" },
  "secrets": ["connection_string"],
  "steps": [
    {
      "task": "transform-config",
      "displayName": "Switch appsettings to $(environment)",
      "inputs": {
        "source": "src/MyApp/appsettings.json",
        "overlay": "src/MyApp/appsettings.$(environment).json",
        "output": "dist/appsettings.json"
      }
    },
    { "task": "dotnet-build", "inputs": { "project": "src/MyApp/MyApp.csproj" }, "retries": 2, "retryDelaySeconds": 5, "timeoutSeconds": 300 },
    { "task": "dotnet-test", "inputs": { "project": ["tests/A.Tests/A.Tests.csproj", "tests/B.Tests/B.Tests.csproj"], "noBuild": true } }
  ]
}
```

A property Loom doesn't recognize, such as a misspelled `"retries"`, is an error (`"$schema"`
is allowed at the top level, for editors). So is an input the task doesn't have.

For completion and validation while you edit, point `"$schema"` at the published JSON schema,
which covers every built-in task's inputs (the
[Loom Runner](https://marketplace.visualstudio.com/items?itemName=putridparrot.loomrunner) VS Code
extension does this for every `*.loom.json` without it):

```json
{ "$schema": "https://loomrunner.com/schema/loom.schema.json", "steps": [] }
```

`loom schema --output loom.schema.json` writes the same schema for the version of Loom you
have, including tasks from your plugins (`--plugins <dir>`; `loom-plugins/` in the current
directory is always scanned). The schema matches names exactly, so use camelCase there even
though Loom itself ignores case.

A project runs on the same engine as a C# workflow (`Workflow.FromProject` builds one from
it), so everything in the C# sections above applies: retries, timeouts, secrets, variables
produced by a step, Azure Pipelines annotations, `--dry-run`, and exit codes.

### Targets

Top-level `"steps"` form a target named `default`, as in C#. For more than one, use
`"targets"`:

```json
{
  "name": "MyApp",
  "variables": { "build_reason": "Manual" },
  "defaultTarget": "all",
  "continueOnError": false,
  "targets": {
    "build": { "steps": [ { "task": "dotnet-build", "inputs": { "project": "MyApp.slnx" } } ] },
    "test": {
      "dependsOn": ["build"],
      "parallel": true,
      "steps": [
        { "task": "dotnet-test", "displayName": "Unit tests", "inputs": { "project": "tests/Unit/Unit.csproj", "noBuild": true } },
        { "task": "dotnet-test", "displayName": "Integration tests", "inputs": { "project": "tests/Integration/Integration.csproj", "noBuild": true } }
      ]
    },
    "docker": {
      "dependsOn": ["build"],
      "when": { "build_reason": { "notEquals": "PullRequest" } },
      "steps": [ { "task": "docker-build", "inputs": { "tag": "myapp:latest" } } ]
    },
    "all": { "dependsOn": ["test", "docker"] }
  }
}
```

- `dependsOn`, `defaultTarget`, `continueOnError` and `parallel` work like `.DependsOn(...)`,
  `.DefaultTarget(...)`, `.ContinueOnError()` and `.Parallel()` in C#, including
  `--target`, `--continue-on-error` and `--fail-fast` on the command line.
- `when` maps variable names to an `equals` or a `notEquals` value; the target runs only
  if every entry holds. Values compare ignoring case and aren't `$(name)`-expanded. As
  with `.When(...)`, a skipped target isn't a failure, and a condition naming a variable
  that isn't defined fails the target.
- A step can have a `when` too, and `"continueOnError": true` to let it fail without failing its target (see [Conditional steps and allowed failures](#conditional-steps-and-allowed-failures)).
- `description` is shown by `--list`, as `.Description(...)` is in C#.
- `requires` lists parameters the target needs, as `.Requires(...)` does in C#, and a
  top-level `maxParallel` works like `.MaxParallel(n)`.
- `exclusive` lists shared resources the target needs to itself, as `.Exclusive(...)` does in C#:
  targets naming the same one never run at the same time (see [Parallelism](#parallelism)).
- `paths` lists the files the target is about, and `project` names a .NET project it's about, as
  `.Paths(...)` and `.Project(...)` do in C#, so `--affected-since` can
  leave it out when none of them changed (see
  [Running only what a change affects](#running-only-what-a-change-affects---affected-since-and---affected-files)).
- `confirm` makes the target ask before the run starts, as `.RequireConfirmation(...)` does in C#:
  `true`, or the question to show, such as `"Deploy $(version) to production?"` (see
  [Targets that ask first](#targets-that-ask-first-requireconfirmation)).
- `incremental` works like `.Incremental(...)`:
  `"incremental": { "inputs": ["src/**/*.cs"], "outputs": ["dist/**"], "variables": ["configuration"] }`.
  `variables` is optional.
- `matrix` makes a target per combination of its axes' values, as `.Matrix(...)` does in C#
  (see [Matrix targets](#matrix-targets-matrix)). `$(matrix.axis)` is the combination's value
  anywhere in the target: its description, `dependsOn`, `requires`, `exclusive`, `paths`, `project`, `confirm`,
  `when` values, `incremental`, and its steps' display names and inputs. `exclude` lists
  combinations to leave out: an entry leaves out every combination with all of its values.

  ```json
  "test": {
    "matrix": {
      "framework": ["net8.0", "net10.0"],
      "os": ["linux", "windows"],
      "exclude": [ { "framework": "net8.0", "os": "windows" } ]
    },
    "dependsOn": ["build"],
    "steps": [
      { "task": "dotnet-test", "displayName": "Test $(matrix.framework) on $(matrix.os)",
        "inputs": { "project": "tests/App.Tests/App.Tests.csproj", "framework": "$(matrix.framework)" } }
    ]
  }
  ```

  This makes `test-net8.0-linux`, `test-net10.0-linux` and `test-net10.0-windows`, and `test`,
  which runs all three. `$(matrix.axis)` naming an axis the matrix doesn't have, or used in a
  target with no `matrix`, is an error when the project loads.

### Sharing targets between projects: `include`

`"include"` takes in other files' variables, secrets, parameters and targets, so several
projects can share one set of targets:

```json
{
  "include": [ "../shared/dotnet.loom.json" ],
  "variables": { "solution": "MyApp.slnx" },
  "targets": {
    "all": { "dependsOn": [ "test", "docker" ] },
    "docker": { "dependsOn": [ "build" ], "steps": [ { "task": "docker-build", "inputs": { "tag": "myapp:$(version)" } } ] }
  }
}
```

```json
// ../shared/dotnet.loom.json
{
  "variables": { "configuration": "Release" },
  "targets": {
    "build": { "steps": [ { "task": "dotnet-build", "inputs": { "project": "$(solution)", "configuration": "$(configuration)" } } ] },
    "test": { "dependsOn": [ "build" ], "steps": [ { "task": "dotnet-test", "inputs": { "project": "$(solution)", "noBuild": true } } ] }
  }
}
```

- An include's path is relative to the file that includes it. Included files can include others;
  a file reached twice is taken in once, and a file that leads back to itself is an error.
- An included file holds only `include`, `variables`, `secrets`, `parameters` and `targets`.
  Settings for the whole run, such as `defaultTarget`, `maxParallel` and top-level `steps`, stay in
  the main project file.
- The including file's variables and parameters win over an included file's, so it can change
  their defaults; a later include's win over an earlier one's. A target defined in two files is an
  error naming both.
- Paths inside an included file's steps, such as a `project` input, are relative to the working
  directory, as every other path is (by default the main project file's folder), not to the
  included file. Use variables, as above, for what differs between projects.
- With `--affected-since`, a target in an included file in a subfolder is about that folder unless it
  says otherwise (see
  [Running only what a change affects](#running-only-what-a-change-affects---affected-since-and---affected-files)).
- Naming a shared file `*.loom.json` gets it the schema's completion in VS Code.

In C#, a workflow is code, so share targets with an extension method in a class library that
each `*.loom.cs` references with `#:project` (or `#:package`, once it's on a feed):

```csharp
public static class DotNetTargets
{
    public static Workflow AddDotNetTargets(this Workflow workflow, string solution) => workflow
        .WithVariable("configuration", "Release")
        .Target("build", t => t.Step("Build", new DotNetBuildTask { Project = solution, Configuration = "$(configuration)" }))
        .Target("test", t => t.DependsOn("build").Step("Test", new DotNetTestTask { Projects = [solution], NoBuild = true }));
}
```

```csharp
#:project ../shared/BuildTargets/BuildTargets.csproj
return await new Workflow("MyApp")
    .AddDotNetTargets("MyApp.slnx")
    .Target("all", t => t.DependsOn("test"))
    .RunAsync(args);
```

### Parameters and finally steps

`"parameters"` declares the values a run needs, as `.WithParameter(...)` does in C#, and
`"userSecretsId"` reads them from .NET user secrets, as `.WithUserSecrets(...)` does.
`"finally"` lists steps that always run: on a target, after its steps (as long as one
started); at the top level, after everything else. See the C# sections above for the rules.

```json
{
  "name": "MyApp",
  "userSecretsId": "my-app-workflow",
  "parameters": {
    "version": { "description": "The package version" },
    "nugetApiKey": { "description": "API key for nuget.org", "fromEnvironment": "NUGET_API_KEY", "secret": true },
    "configuration": { "default": "Release" }
  },
  "targets": {
    "integration": {
      "description": "Run the integration tests against a local database",
      "steps": [
        { "task": "docker-compose-up", "displayName": "Start database", "inputs": { "service": "db" } },
        { "task": "dotnet-test", "inputs": { "project": "tests/Integration/Integration.csproj", "configuration": "$(configuration)" } }
      ],
      "finally": [
        { "task": "docker-compose-down", "displayName": "Stop database" }
      ]
    }
  },
  "finally": [ { "task": "delete-files", "inputs": { "from": ".", "files": "*.tmp" } } ]
}
```

```sh
dotnet run --project src/Loom.Cli -- tasks
dotnet run --project src/Loom.Cli -- run myapp.loom.json --environment staging
dotnet run --project src/Loom.Cli -- run myapp.loom.json --target docker --set build_reason=PullRequest
```

```text
loom run <file> [options]           Run a workflow: a *.loom.json project file, or a C# one
                                    (*.loom.cs), which needs the .NET 10 SDK
loom <file> [options]               The same, for a file ending in .json or .cs
loom hooks install [<file>...]      Set up git hooks that run the workflows' targets, for this clone,
                                    keeping those already installed (--force: replace another tool's)
loom hooks uninstall                Remove them
loom hooks list [<file>...]         Show the workflows' hooks and whether they're installed
loom hooks run <hook> [<file>]      Run a hook's targets, as git would
                                    (--verbose: with all their output)
loom doctor [<file>] [options]      Check that this machine has what a workflow needs: programs, the
                                    .NET SDK, parameters and git hooks (--target <name>: for that
                                    target; --json: for tools)
loom tasks [--plugins <dir>]        List registered tasks (built-in and plugin) with what each does
loom tasks <task> [--plugins <dir>] Show what a task does and the inputs it takes
loom schema [--output <file>] [--plugins <dir>]
                                    Write a JSON schema for *.loom.json files, covering the
                                    registered tasks' inputs (to standard output by default)
loom --help                         Show usage
loom --version                      Show Loom's version

Options for 'run':
  --target <name>              Run this target and what it depends on (default: the default target)
  --affected-since <ref>       Run only the targets affected by what changed since this branch, tag
                               or commit split from HEAD, and what they depend on
  --uncommitted                With --affected-since or --affected: count uncommitted changes too
                               (default, except in CI; --no-uncommitted leaves them out)
  --affected-files <file>      The same, for the changed files listed in this file, one per line
                               (- reads standard input)
  --affected                   In a pull request build: --affected-since its target branch
  --step <name>                Run only steps with this display name or task name
  --environment <name>         Shorthand for --set environment=<name>; also reads loom.<name>.json
                               or loom.<name>.env, if there
  --set <name=value>           Set a variable or parameter (repeatable)
  --variables <file>           Set variables and parameters from a .json or .env file (repeatable;
                               --set wins, then the later file)
  --working-directory <dir>    Base directory for relative paths
  --continue-on-error          Keep running what doesn't depend on a failure; --fail-fast stops at the first
  --verbose                    Enable debug-level logging
  --dry-run                    Print the plan without executing anything
  --force                      Run incremental targets even when they're up to date
  --max-parallel <n>           Run at most n steps at once (default: no limit, or the workflow's)
  --report <file>              Write a JSON report of the run: each target's and step's result
  --log-file <file>            Also write the full log, debug included, to this file (replacing it)
  --list                       List the targets and parameters (with --affected and the like, only
                               the targets that would run)
  --doctor                     Check that this machine has what the targets need: programs, the .NET SDK,
                               parameters and git hooks
  --json                       With --list, --dry-run or --doctor: print it as JSON, for tools
  --graph                      Print the targets and their dependencies as a Mermaid flowchart
                               (with --target, only what it pulls in)
  --ci <auto|none|azure|github>
                               Which CI system's annotations and log groups to emit (default: auto, which
                               detects Azure Pipelines and GitHub Actions)
  --no-ci-summary              Don't add a table of the run's targets to the CI run's summary page
  --group-output               Print each target's log as one block when it finishes, so targets
                               running at once don't interleave (--no-group-output: as it happens)
  --yes, -y                    Run targets that need confirmation without asking (for CI)
  --help, -h                   Show this help
  --plugins <dir>              Extra directory to scan for plugin task assemblies (repeatable).
                               "loom-plugins" next to the project file is always scanned too.
```

For a project file, relative paths are resolved from its directory unless `--working-directory`
is given. For a C# workflow they're resolved from the current directory, as with `dotnet run`, and
every option but `--plugins` works.

### Task options

In JSON, each task option is an entry in `"inputs"`, named like the C# property but in
camelCase. A value is a string, a number or `true`/`false`; a list option (marked *list*
below) takes an array, each item expanded on its own, or a single string as a one-item list.
`$(name)` works in any of them.

| Task | Inputs (C# property where the name differs) |
|---|---|
| `transform-config` | `source`, `overlay` (*list*, `Overlays`), `output`, `optionalOverlays`, `keyPaths` |
| `render-template` | `template`, `output`, `allowUndefined` |
| `exec` | `command`, `arguments` (*list*; a string is split like a shell), `workingDirectory`, `captureStdoutAs`, `captureStderrAs`, `logOutput`, `standardInput`, `successExitCodes` (*list* of numbers), `captureExitCodeAs` |
| `docker-build` | `dockerfile`, `context`, `tag` (*list*, `Tags`), `target`, `platform`, `buildArgs` (*list*), `secrets` (*list*), `noCache` |
| `docker-login` | `registry`, `username`, `password` |
| `docker-push` | `tag` (*list*, `Tags`) |
| `wait-for-http` | `url`, `expectedStatus` (*list* of numbers), `contains`, `timeoutSeconds`, `intervalSeconds` |
| `http-request` | `url`, `method`, `headers` (*list*), `body`, `bodyFile`, `contentType`, `expectedStatus` (*list* of numbers), `captureBodyAs`, `captureStatusAs`, `timeoutSeconds` |
| `docker-compose-up` | `file` (*list*, `Files`), `projectName`, `service` (*list*, `Services`), `wait`, `build` |
| `docker-compose-down` | `file` (*list*, `Files`), `projectName`, `volumes`, `removeOrphans` |
| `download-file` | `url`, `output`, `sha256`, `headers` (*list*), `overwrite`, `timeoutSeconds` |
| `copy-files` | `from`, `files` (*list*), `to`, `flatten`, `overwrite` |
| `delete-files` | `from`, `files` (*list*) |
| `clean-directory` | `directory` (*list*, `Directories`) |
| `zip` | `from`, `files` (*list*), `output` |
| `replace-in-file` | `from`, `files` (*list*), `find`, `replace`, `regex`, `failIfNotFound` |
| `unzip` | `archive`, `to`, `overwrite` |
| `xml-peek` | `file`, `xpath` (`XPath`), `namespaces` (*list*), `variable`, `default` |
| `xml-poke` | `file`, `xpath` (`XPath`), `namespaces` (*list*), `value`, `failIfNotFound` |
| `json-peek` | `file`, `path`, `variable`, `default` |
| `json-poke` | `file`, `path`, `value`, `asJson`, `failIfNotFound` |
| `release-notes` | `file`, `version`, `variablePrefix`, `notesFile` |
| `ci-build-number` | `number` |
| `ci-build-tag` | `tag` (*list*, `Tags`) |
| `github-release` | `tag`, `target`, `title`, `notes`, `notesFile`, `generateNotes`, `draft`, `prerelease`, `from`, `files` (*list*), `allowExisting`, `repository`, `token`, `apiUrl`, `captureUrlAs` |
| `azure-login` | `clientId`, `tenantId`, `clientSecret`, `certificateFile`, `federatedToken`, `federatedTokenFile`, `subscription`, `allowNoSubscriptions`, `environmentVariables` (*list*) |
| `acr-login` | `registry`, `environmentVariables` (*list*) |
| `acr-build` | `registry`, `tag` (*list*, `Tags`), `dockerfile`, `context`, `target`, `platform`, `buildArgs` (*list*), `secretBuildArgs` (*list*), `noCache`, `noPush`, `environmentVariables` (*list*) |
| `acr-clean-tags` | `registry`, `repository` (*list*, `Repositories`), `keep`, `olderThanDays`, `keepTags` (*list*), `deleteImages`, `dryRun`, `environmentVariables` (*list*) |
| `azure-keyvault-secret` | `vault`, `secret` (`SecretName`), `variable`, `version`, `environmentVariables` (*list*) |
| `dotnet-restore` | `project`, `lockedMode` |
| `dotnet-build` | `project`, `configuration`, `noRestore` |
| `dotnet-test` | `project` (*list*, `Projects`), `configuration`, `noBuild`, `noRestore`, `framework`, `filter`, `logger` (*list*, `Loggers`), `resultsDirectory`, `collect` (*list*), `publishResults`, `publishCoverage`, `coverageReport`, `minimumCoverage` |
| `dotnet-format` | `project`, `verifyNoChanges`, `severity` |
| `dotnet-tool-restore` | `toolManifest` |
| `dotnet-pack` | `project`, `configuration`, `output`, `version`, `includeSymbols`, `noBuild`, `noRestore` |
| `dotnet-publish` | `project`, `configuration`, `output`, `runtime`, `framework`, `selfContained`, `noBuild`, `noRestore` |
| `nuget-push` | `package` (*list*, `Packages`), `source`, `apiKey`, `skipDuplicate` |
| `git-clone` | `repository`, `destination`, `branch`, `depth`, `submodules` |
| `git-checkout` | `directory`, `ref`, `createBranch` |
| `git-info` | `directory`, `tagPrefix`, `variablePrefix` |
| `git-version` | `directory`, `tagPrefix`, `increment`, `paths` (*list*), `project` (*list*, `Projects`), `prereleaseLabel`, `buildMetadata`, `variablePrefix`, `allowShallow` |
| `git-tag` | `directory`, `tag`, `message`, `commit`, `force` |
| `git-push` | `directory`, `remote`, `ref` (*list*, `Refs`), `tags`, `forceWithLease` |
| `commit-message` | `directory`, `types` (*list*), `scopes` (*list*), `requireScope`, `maxLength`, `since` |
| `changelog-update` | `file`, `directory`, `tagPrefix`, `paths` (*list*), `project` (*list*, `Projects`), `sections` (*list*), `allowShallow` |

Every task that runs a program (`exec`, the `docker-`, `dotnet-`, `git-` tasks and
`nuget-push`) also takes `environmentVariables` (*list*), as `KEY=VALUE` items set for that
program only, e.g. `"environmentVariables": ["DOTNET_CLI_TELEMETRY_OPTOUT=1", "TOKEN=$(token)"]`.

In C# you can still give string inputs with `.Step(name, task, s => s.Input("key", "value"))`
(or `.Input("key", ["a", "b"])` for a list), for example when a flag comes from a variable:
`s.Input("noCache", "$(no_cache)")`. Setting the same option both ways is an error.

Built-in tasks are added by implementing `ITask` in whichever domain project it belongs
to — `Loom.Tasks`, `Loom.Tasks.DotNet`, `Loom.Tasks.Git`, `Loom.Tasks.GitHub`, `Loom.Tasks.Azure`, or a new one
for a new domain — and registering it in that project's own `AddXyzTasks()` extension method;
`Loom.Cli` calls all of them (`AddLoomBuiltInTasks().AddDotNetTasks().AddGitTasks().AddGitHubTasks().AddAzureTasks()`), so every
domain's tasks are still available out of the box, just organized by project instead of
piled into one. Adding a task this way requires Loom's own source, though. For a task you
want to add *without* it, see plugins, next.

### Plugins: adding a task without Loom's source

A JSON project references a task by name (`"task": "my-custom-task"`), so unlike the
fluent workflow — where you can always just `#:package`/`#:project` a task's assembly and
write `new MyCustomTask()` — there's no way to add one from outside Loom's own source,
unless the `loom` CLI can find it itself. That's what plugins are: a class implementing
`ITask`, built against nothing but the `LoomRunner.Core` package, dropped into a directory as a
compiled assembly.

`loom` always scans a `loom-plugins/` folder next to the project file (and its immediate
subdirectories - one level deep), and `--plugins <dir>` (repeatable) adds more directories
to scan the same way. Every `*.dll` found is loaded in its own isolated context, and every
public `ITask` implementation with a parameterless constructor found inside is registered -
by whatever its `Name` returns - alongside the built-in tasks. `loom tasks` marks which ones
came from a plugin:

```sh
loom tasks --plugins samples/plugin/loom-plugins
#   ...
#   sample-greet (plugin)
#   ...
```

`samples/plugin/` is a complete, real example: `LoomSamplePlugin.csproj` is an ordinary
class library with a single `PackageReference` to `LoomRunner.Core` (resolved from the "local"
feed the same way `samples/consumer/` resolves the whole package - see
[Packaging](#packaging-and-using-loom-from-another-repo) below) and one task,
`GreetingTask`. It builds straight into `samples/plugin/loom-plugins/LoomSamplePlugin/`
(its `OutputPath`), so the demo is just:

```sh
dotnet build samples/plugin/LoomSamplePlugin.csproj
dotnet run --project src/Loom.Cli -- run samples/plugin/demo.loom.json
```

**Start your task's name with a prefix of your own,** such as `acme-deploy`, so it doesn't clash with
another plugin's, or with a built-in task that a later version of Loom adds. If two tasks do have the
same name, ignoring case, Loom never picks one: a workflow with a step that uses the name fails before
anything runs, and any other workflow runs with a warning. Both name the two classes and the plugin's file:

```text
loom: More than one task is called 'git-version': Loom.Tasks.Git.GitVersionTask (built in) and Acme.GitVersionTask (C:\build\loom-plugins\Acme\Acme.dll). Rename the plugin's task, with a prefix of your own such as 'my-git-version'.
```

An assembly that fails to load, or a type that fails to
instantiate, is logged as a warning and skipped rather than failing the whole run - one
broken plugin doesn't take every other task down with it.

`loom schema --plugins <dir>` includes a plugin's tasks. A task's inputs are read from its
option properties (`InputString`, `bool?`, `int?`, `IReadOnlyList<InputString>?`,
`IReadOnlyList<int>?`), named like the property in camelCase. Mark a required input, or one
named differently from its property, with `[TaskInput(Name = "tag", Required = true)]`. A task
with no option properties, such as one that only reads `context.Inputs`, accepts any inputs in
the schema.

Describe the task with `[TaskDescription]` and each input with `Description`, in plain text for
people writing JSON workflows. `loom tasks` and `loom tasks <name>` show them, and so does the
schema, so editors show them on hover and in completion:

```csharp
[TaskDescription("Logs a greeting and stores it in the greeting variable.")]
public sealed class GreetingTask : ITask
{
    public string Name => "sample-greet";

    [TaskInput(Name = "name", Description = "Who to greet. Defaults to world.")]
    public InputString Person { get; init; }

    [TaskInput(Description = "Shout it. Defaults to false.")]
    public bool? Loud { get; init; }
    // ...
}
```

```text
$ loom tasks sample-greet --plugins loom-plugins
sample-greet

  Logs a greeting and stores it in the greeting variable.

Inputs:
  name  text        Who to greet. Defaults to world.
  loud  true/false  Shout it. Defaults to false.
```

A task that sets workflow variables for later steps says which, so `--dry-run` lists them
under the step and doesn't report a later `$(name)` as undefined. Implement `ISetsVariables`; its `inputs` are the step's string
inputs as written, for a variable name given as an input:

```csharp
public sealed class StampTask : ITask, ISetsVariables
{
    public string Name => "stamp";

    public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs) => ["build_stamp"];

    public Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        context.Workflow.SetVariable("build_stamp", DateTime.UtcNow.ToString("yyyyMMddHHmm"));
        return Task.CompletedTask;
    }
}
```

`SetVariable` keeps a value given with `--set`. If your task might be used twice in a workflow, let
its variables be renamed with a `variablePrefix` input, as `git-version` does; `--dry-run` suggests
it when two steps [set the same name](#a-step-can-produce-a-variable-for-later-steps).

A task that starts other programs says which in the same way, by implementing `IRunsPrograms`, so
`loom doctor` and `--dry-run` can tell whether a machine has them:

```csharp
public IEnumerable<string> ProgramsRun(IReadOnlyDictionary<string, string> inputs) => ["terraform"];
```

`[TaskDescription]`, `Description` and `ISetsVariables` arrived in 0.3.0, `IRunsPrograms` in
0.14.0 and `SetVariable` in 0.15.0. With an older `LoomRunner.Core`, leave them out, and write to
`context.Workflow.Variables` instead of calling `SetVariable`.

**Testing a task.** Add the `LoomRunner.Testing` package to your test project, at the same
version as `LoomRunner.Core`. Its `TaskHarness` runs a task the way a workflow step does: give it
inputs, variables and secrets, run the task, then check what it logged, the variables it set and
the programs it ran. It works with any test framework (these examples use xUnit):

```csharp
using Loom.Testing;

[Fact]
public async Task GreetsTheNamedPerson()
{
    var harness = new TaskHarness().WithVariable("who", "Ada").WithInput("name", "$(who)");

    await harness.RunAsync(new GreetingTask());

    Assert.Equal("Hello, Ada! (from a Loom plugin)", harness.Variables["greeting"]);
    Assert.Contains("Hello, Ada! (from a Loom plugin)", harness.Logger.Messages);
}
```

As in a real run, `$(name)` in an input is expanded (an undefined one is an error), a secret given
with `WithSecret` is redacted from `harness.Logger`, and a misspelled input fails the task if it
names its inputs with `TaskOptions`. `samples/plugin-tests` has the sample plugin's tests.

A task that runs a program should start it with `ProcessRunner.RunCheckedAsync`, or
`ProcessRunner.RunAsync(context, ...)` when the task decides itself what an exit code means. Both
go through `context.Workflow.Processes`, an `IProcessRunner` that starts real processes in a run.
The harness puts a `FakeProcessRunner` there instead, which starts nothing, records each command
and answers with the exit code and output you script, so the program needn't be installed:

```csharp
var harness = new TaskHarness("Deploy").WithInput("site", "staging");
harness.Processes.RespondToProgram("deploy-tool", exitCode: 1, error: "site is locked");

await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(new DeployTask()));
Assert.Equal(["deploy-tool --site staging"], harness.Processes.CommandLines);
```

Each recorded `ProcessRequest` carries the program, its arguments, the working directory and the
`ProcessRunOptions` (standard input, environment variables and so on), for checking that a
password went on standard input rather than the command line, say. To check a whole C# workflow
the same way, set a `FakeProcessRunner` on it with `.WithProcessRunner(processes)`. The static
`ProcessRunner.RunAsync` overloads that take no context always start a real process.
`IProcessRunner` and `LoomRunner.Testing` arrived in 0.5.0.

**Give each plugin its own subfolder** (`loom-plugins/PluginA/`, `loom-plugins/PluginB/` -
exactly what `dotnet publish -o loom-plugins/PluginA` produces), rather than dropping every
plugin's full publish output flat into `loom-plugins/` itself. A plugin's dependencies
resolve relative to its own folder, so two subfolders can each carry a different, even
incompatible, version of the same third-party library (PluginA on `Newtonsoft.Json` 12.x,
PluginB on 13.x, say) with no conflict — verified live: each loaded and reported its own
correct version, nothing shared, nothing overwritten. Flat is only safe for a plugin with
no dependencies of its own beyond `Loom.Core` — dumped in a shared folder, two plugins'
same-named dependency files would silently overwrite each other on disk before Loom ever
got a chance to load anything.

That "beyond `Loom.Core`" carve-out needs its own explanation, because it's the subtle part:
`Loom.Core` itself — the `ITask`/`StepContext` contract every plugin is built against — is
deliberately *never* loaded from a plugin's own folder, even if it has its own copy sitting
right there (which `dotnet publish` will happily put there, copying every resolved
dependency whether the plugin needs its own copy or not). Every plugin's load context
checks whether Loom's host process already has a given assembly loaded — `Loom.Core`
always will — and defers to that copy instead. Skipping this check was an actual bug
during development: a plugin published (not just built) with `dotnet publish` carried
its own `Loom.Core.dll`, which loaded as a second, separate copy of `ITask` that didn't
unify with the host's — so `is ITask` silently returned false for every one of its tasks,
and the plugin just vanished with no error at all. The fix is the same idea as the
version-isolation case, applied in the opposite direction: contract assemblies must always
be shared; only a plugin's own private dependencies should ever resolve to its own folder.

This is JSON-mode only. The fluent `Workflow` doesn't need it: referencing a task's
assembly directly (typed, IntelliSense-friendly, checked at compile time) is strictly
better than an invisible reflection lookup by string name when you're already writing C#.

## Using in CI: Azure Pipelines and GitHub Actions

Loom needs no special pipeline task or action — call it like any other CLI step. For a complete
Azure DevOps pipeline that versions, builds, tests and pushes an image to Azure Container Registry
as a service principal, see [samples/azure-devops](samples/azure-devops/README.md). Azure Pipelines:

```yaml
steps:
  - task: UseDotNet@2
    inputs:
      version: '10.x'   # match the SDK in your global.json
  - script: dotnet run workflow.loom.cs -- --environment $(environment)
    displayName: 'Run Loom workflow'
```

GitHub Actions:

```yaml
steps:
  - uses: actions/checkout@v7
  - uses: actions/setup-dotnet@v6
    with:
      global-json-file: global.json
  - run: dotnet run workflow.loom.cs -- --target test
```

Loom detects which one it runs under, from the variable each sets on every run (`TF_BUILD`
for Azure Pipelines, `GITHUB_ACTIONS` for GitHub Actions), and uses its logging commands:

- A failed step is an error annotation, and a target skipped because a dependency failed is
  a warning: [`##vso[task.logissue]`](https://learn.microsoft.com/azure/devops/pipelines/scripts/logging-commands)
  or [`::error::`/`::warning::`](https://docs.github.com/actions/reference/workflow-commands-for-github-actions).
- Each step's log is a collapsible group (`##[group]` or `::group::`) named after the step.
  Groups can't overlap, so a step gets one only while it is the only step running; steps that
  run alongside others (concurrent targets, `.Parallel()`) log ungrouped.

Secrets are redacted from annotations and group names as from everything else.
`--ci azure`, `--ci github` or `--ci none` overrides the detection, for example to see the
commands when trying things locally; `--ci auto` is the default. `--ado` and `--no-ado`
still work, as `--ci azure` and `--ci none`.

#### A monorepo pipeline: only what a pull request affects

`--affected` limits a pull request build to the targets it affects (see
[Running only what a change affects](#running-only-what-a-change-affects---affected-since-and---affected-files)).
It compares with the target branch, so the checkout needs the full history. In one job:

```yaml
# Azure Pipelines
steps:
  - checkout: self
    fetchDepth: 0
  - script: dotnet run workflow.loom.cs -- --target test --affected
    condition: eq(variables['Build.Reason'], 'PullRequest')
  - script: dotnet run workflow.loom.cs -- --target test
    condition: ne(variables['Build.Reason'], 'PullRequest')
```

For a job per project instead, each on its own agent, list the targets as JSON and make a matrix of
them. These pipelines have a target for each project, `test-api` and `test-web`, and a `test` that
groups them. A pull request runs a job for each one it affects, and a push to `main` runs them all:

```yaml
# Azure Pipelines
jobs:
  - job: plan
    pool: { vmImage: ubuntu-latest }
    steps:
      - checkout: self
        fetchDepth: 0
      - bash: |
          set -euo pipefail
          affected=""
          if [ "$BUILD_REASON" = "PullRequest" ]; then affected="--affected"; fi
          dotnet run workflow.loom.cs -- --target test $affected --list --json > targets.json
          matrix=$(jq -c '[.targets[] | select(.affected != false and (.name | startswith("test-")))
            | { key: (.name | gsub("[^A-Za-z0-9_]"; "_")), value: { target: .name } }] | from_entries' targets.json)
          echo "##vso[task.setvariable variable=matrix;isOutput=true]$matrix"
        name: affected

  - job: test
    dependsOn: plan
    condition: and(succeeded(), ne(dependencies.plan.outputs['affected.matrix'], '{}'))
    pool: { vmImage: ubuntu-latest }
    strategy:
      matrix: $[ dependencies.plan.outputs['affected.matrix'] ]
    steps:
      - script: dotnet run workflow.loom.cs -- --target $(target)
```

```yaml
# GitHub Actions
jobs:
  plan:
    runs-on: ubuntu-latest
    outputs:
      targets: ${{ steps.affected.outputs.targets }}
    steps:
      - uses: actions/checkout@v7
        with: { fetch-depth: 0 }
      - uses: actions/setup-dotnet@v6
        with: { global-json-file: global.json }
      - id: affected
        shell: bash
        run: |
          affected=""
          if [ "$GITHUB_EVENT_NAME" = "pull_request" ]; then affected="--affected"; fi
          dotnet run workflow.loom.cs -- --target test $affected --list --json > targets.json
          targets=$(jq -c '[.targets[] | select(.affected != false and (.name | startswith("test-"))) | .name]' targets.json)
          echo "targets=$targets" >> "$GITHUB_OUTPUT"

  test:
    needs: plan
    if: needs.plan.outputs.targets != '[]'
    runs-on: ubuntu-latest
    strategy:
      matrix:
        target: ${{ fromJSON(needs.plan.outputs.targets) }}
    steps:
      - uses: actions/checkout@v7
      - uses: actions/setup-dotnet@v6
        with: { global-json-file: global.json }
      - run: dotnet run workflow.loom.cs -- --target ${{ matrix.target }}
```

- Each job runs its target with everything it depends on, so a shared `build` runs in each one. The
  filter on the name leaves out the `test` group and those dependencies.
- When nothing is affected the matrix is empty, and the condition skips the job. A pull request
  whose required check is one of the matrix jobs would then wait for it, so require a check that
  always reports instead.
- Without `--affected`, the JSON has no `affected`, and `select(.affected != false ...)` keeps
  every target.

#### Passing variables to later pipeline steps

`ExportToCi(...)` names variables to hand to the pipeline when the run ends, for steps after
Loom's to use. In JSON it is `"exportToCi": ["version", "image_tag"]` at the top level.

```csharp
workflow
    .Target("version", t => t.Step("Read version", new GitInfoTask()))
    .ExportToCi("git_version", "git_short_commit");
```

Under GitHub Actions each one is written to `GITHUB_OUTPUT`, so give the step an `id` and read
`steps.<id>.outputs.git_version`. Under Azure Pipelines it becomes a pipeline variable,
`$(git_version)` in later steps of the job, and an output variable
(`$[ dependencies.<job>.outputs['<step>.git_version'] ]`) for later jobs. A secret is masked on
GitHub and marked `issecret` on Azure. A variable that isn't set when the run ends, for
example because its step was skipped, is left out with a note in the log. Names may contain
letters, digits, `_`, `-` and `.`. Outside CI, nothing is exported.

#### Setting the build number

**`ci-build-number`** sets the pipeline run's build number, typically to the version
`git-version` worked out, so the run and what it builds share a version. In Azure Pipelines it
becomes the run's name and `$(Build.BuildNumber)` for later steps and jobs. Anywhere else it does
nothing but say so in the log: GitHub Actions has no build number (a run's name comes from
`run-name` in the workflow file), and a local run has no CI system.

```csharp
.Target("version", t => t
    .Step("Version", new GitVersionTask())
    .Step("Build number", new CiBuildNumberTask { Number = "$(build_version)" }))
```

```json
{ "task": "ci-build-number", "inputs": { "number": "$(build_version)" } }
```

The number is checked against Azure Pipelines' rules wherever it runs, so a workflow that works
locally doesn't fail in the pipeline: at most 255 characters, one line, none of
`" / : < > \ | ? @ *`, and not ending with `.`. A SemVer version, including `+` build
metadata, is fine. A task of your own can do the same with
`context.Workflow.SetCiBuildNumber(number)`, which returns false when there's no build number to
set; `context.Workflow.CiSystem` says which CI system the run reports to.

#### Tagging the run

**`ci-build-tag`** tags the pipeline run, for example with the version, or `release` for a run
that published one. In Azure Pipelines the tags show on the run, filter the list of runs, and can
trigger a release pipeline or a pipeline resource (`##vso[build.addbuildtag]`). Anywhere else it
does nothing but say so in the log, as `ci-build-number` does: GitHub Actions has no run tags.

```csharp
.Step("Tag", new CiBuildTagTask { Tags = ["$(build_version)", "release"] })
```

```json
{ "task": "ci-build-tag", "inputs": { "tag": ["$(build_version)", "release"] } }
```

Each tag must be one line; spaces around it are trimmed, and a tag given twice is added once.
A task of your own can do the same with `context.Workflow.AddCiBuildTag(tag)`, which returns
false when there's nothing to tag.

#### Test results

`dotnet-test` with `PublishResults = true` puts each project's results in Azure Pipelines' Tests
tab, and a table of them on the run's summary in Azure Pipelines and GitHub Actions; see
[.NET](#net-restore-build-test-pack-publish-and-push). A task of your own can do the same:
`context.Workflow.PublishCiTestResults(files, title)` publishes `.trx` files to the Tests tab, and
`context.Workflow.AppendCiSummary(markdown)` adds markdown to the run's summary. Each
returns false when the CI system has nowhere to put them.

The summary has secret values redacted, like the log. In GitHub Actions it is the job summary,
written as the run goes. In Azure Pipelines, which takes a summary as a whole markdown file, the
run's markdown collects in a `Loom.md` file in `$(Agent.TempDirectory)`, uploaded when the run
finishes (`##vso[task.uploadsummary]`), failed or not; it appears on the run's Extensions tab.
`--ci azure` on your own machine, with no agent to upload to, writes no summary.

`PublishCoverage = true` does the same for code coverage: one merged Cobertura report in Azure
Pipelines' Code Coverage tab, and a table per assembly on the run's summary.
`context.Workflow.PublishCiCoverage(coberturaFile)` publishes a report of your own to the Code
Coverage tab.

#### The run's summary

When a run finishes, failed or not, Loom adds its own table to the same summary, under anything
its steps added: the targets that ran, each one's result and time, then the steps that failed,
and those that failed but were allowed to, with their errors.

```markdown
### ❌ build: test failed after 1m 12s

| Target | Result | Time |
| --- | --- | ---: |
| compile | ✅ succeeded | 41.0s |
| test | ❌ failed | 31.2s |
| package | ➖ not run |  |

Failed:

- **[test] Unit tests**: 'dotnet test' failed for 1 project(s): 'tests/A.Tests/A.Tests.csproj' exited with code 1
```

It's on by default. `--no-ci-summary` leaves it out of one run; `.CiSummary(false)` in C#, or
`"ciSummary": false` at the top of a JSON project, leaves it out of every run.

This repo's own [CI](.github/workflows/ci.yml) works this way: each job runs a target of
`workflow.loom.cs` (`test` on Windows and Linux, with a results table per test project and the
run's table on the run's summary page, then `pack`, then `publish` for a `v*` tag).

## Packaging and using Loom from another repo

`workflow.loom.cs`'s `#:project src/Loom.Core/...` only works next to a checkout of Loom's
source, which is fine for this repo building itself but not for reuse elsewhere. Anywhere
else, reference Loom's NuGet packages; [Packages](#packages) above says what each one is for.

Reference only what a workflow uses; one that only runs git tasks needs `LoomRunner.Core` and
`LoomRunner.Tasks.Git`. `samples/consumer/workflow.loom.cs` is what another repo's workflow
looks like:

```csharp
#:package LoomRunner.Core@0.14.0
#:package LoomRunner.Tasks@0.14.0

using Loom.Core;
using Loom.Tasks;

return await new Workflow("ConsumerApp")
    .WithParameter("environment", "Which appsettings overlay to apply", defaultValue: "dev")
    .Step("Switch appsettings to $(environment)", new TransformConfigTask
    {
        Source = "appsettings.json",
        Overlays = ["appsettings.$(environment).json"],
        Output = "appsettings.generated.json",
    })
    .RunAsync(args);
```

### Starting a workflow: `dotnet new loom`

The `LoomRunner.Templates` package (from 0.3.0) has a `dotnet new` template
that writes a `workflow.loom.cs` for a .NET repository, with `build`, `test` (the default) and
`pack` targets and a `configuration` parameter:

```sh
dotnet new install LoomRunner.Templates
cd my-repo
dotnet new loom                         # builds the solution in the current directory
dotnet new loom --solution src/App.slnx # or a particular solution or project
dotnet run workflow.loom.cs -- --list
dotnet run workflow.loom.cs -- --target pack
```

`--loom-version` picks another version of the `LoomRunner.*` packages; by default it's the
version the template was released with. The workflow is named after the folder, or `--name`.
The template is in `templates/Loom.Templates/`; to try a change, pack it and install the
package: `dotnet pack templates/Loom.Templates -o artifacts/templates`, then
`dotnet new install artifacts/templates/LoomRunner.Templates.<version>.nupkg`.

### Packages in this repo

In this repo, the samples restore the packages from `local-packages/`, which `nuget.config`
lists before nuget.org. Pack them there first:

```sh
dotnet pack Loom.slnx -c Release -o local-packages
cd samples/consumer
dotnet run workflow.loom.cs -- --environment staging
```

NuGet caches a package by ID and version, so after changing Loom, clear the cached copy
(`dotnet nuget locals global-packages --clear`) or pack a new version (`-p:Version=0.14.0-dev.1`).

### Releasing

`workflow.loom.cs` has a `pack` target, which packs every package (with its `.snupkg` symbols,
Source Link and this README) into `artifacts/packages/`, and a `publish` target, which pushes
them to nuget.org:

```sh
dotnet run workflow.loom.cs -- --target pack --set build_version=0.14.0-local
NUGET_API_KEY=... dotnet run workflow.loom.cs -- --target publish
```

`pack` takes the version from `git-version`: a `v*` tag on the commit gives that version, and a
commit after `v0.14.0` gives a pre-release such as `0.14.1-alpha.3`, so packages built between
releases never carry a released version number. `--set build_version=...` picks one by hand. It
needs the full history, so CI checks out with `fetch-depth: 0`. `<Version>` in
`Directory.Build.props` is the version of a plain `dotnet build` or `dotnet pack`; when you change
it, change the template's `loomVersion` default in
`templates/Loom.Templates/content/workflow/.template.config/template.json` to match, since a test
checks they agree. CI packs every build and publishes only a tag: pushing `v0.14.0` tests on
Windows and Linux, packs version `0.14.0` and publishes it. Then the `release` target makes the
GitHub release for the tag, titled "Loom 0.14.0", with the `## 0.14.0` section of `CHANGELOG.md` as
its notes and the packages attached. It fails if the changelog has no section for the version,
so rename `## Unreleased` to the version before tagging. A re-run updates the release rather
than failing.
Publishing skips a version that is already on nuget.org rather than failing.

CI publishes with nuget.org **trusted publishing**, so no API key is stored in GitHub. The
`publish` job exchanges GitHub's OIDC token for a nuget.org key that lasts an hour
(`NuGet/login`). That needs, once:

1. On nuget.org: your profile name → **Trusted Publishing** → add a policy with repository owner
   `putridparrot`, repository `loom`, workflow file `ci.yml` (the file name only) and
   environment `nuget.org`. Set its scope to allow publishing new packages as well as new
   versions (the first release creates the packages), and its glob pattern to `LoomRunner.*`,
   so the policy covers only Loom's packages and not everything the account owns.
2. In GitHub: a `nuget.org` environment (Settings → Environments) that only `v*` tags may
   deploy to, and a `NUGET_USER` secret on it holding your nuget.org profile name, not your
   email address. Adding a required reviewer, so each release waits for approval, needs a public
   repository or a paid GitHub plan.

A new policy may start as temporarily active for 7 days and lapse if nothing is published in
that time (nuget.org lets you restart the window). The first successful publish makes it
permanent. Publishing locally still takes an API key: `NUGET_API_KEY=... dotnet run workflow.loom.cs -- --target publish`.

The packages are named `LoomRunner.*` because `Loom.*` is taken on nuget.org. Namespaces,
assemblies and the installed command are still `Loom`/`loom`. The package ID is set by
`PackageId`, the command by `ToolCommandName` in `src/Loom.Cli/Loom.Cli.csproj`.

Before the first release, and once for the account that publishes:

- **Reserve the `LoomRunner.` ID prefix** on nuget.org, so no one else can publish a
  `LoomRunner.*` package and ours show the verified checkmark. Request it by email to
  account@nuget.org from the publishing account. See the nuget.org docs on "ID prefix
  reservation" for the current process. Approval may need the first packages to be published,
  or about to be.

#### Releasing the VS Code extension

The extension in `editors/vscode/` has its own version (in its `package.json`) and its own tags:
pushing `vscode-v0.1.0` releases version `0.1.0` of the extension and nothing else. The NuGet
jobs skip these tags, and `git-info` doesn't take them for a `v*` release tag. CI tests the
extension, checks that the tag matches `package.json`, publishes the `.vsix` to the Visual
Studio Marketplace as `putridparrot.loomrunner`, and attaches it to a GitHub release.

The Marketplace accepts only `major.minor.patch` versions, so an odd minor version (`0.1.x`,
`0.3.x`) is published as a pre-release and an even one (`0.2.x`) as a release. Bump the version
and the extension's `CHANGELOG.md` in a PR, then tag the merge commit.

CI publishes with Marketplace **trusted publishing** (`vsce publish --oidc`), so no token is
stored in GitHub. That needs, once:

1. On marketplace.visualstudio.com/manage: the `putridparrot` publisher → **Trusted
   Publishing** → a policy with repository owner `putridparrot`, repository `loom`, workflow file
   `ci.yml` and environment `vscode-marketplace`.
2. In GitHub: a `vscode-marketplace` environment that only `vscode-v*` tags may deploy to.

CI can also publish the same `.vsix` to **Open VSX** (open-vsx.org), for VSCodium, Cursor and
other editors that don't use the Microsoft Marketplace. That step is **off for now**: it runs only
when the repository variable `OPENVSX_ENABLED` is `true`
(`gh variable set OPENVSX_ENABLED --body true`), which waits on the open-vsx.org account. Open
VSX's trusted publishing only works once the extension has a version there, so the setup is in
two stages:

1. Once: sign in to open-vsx.org with GitHub, link an Eclipse account (its GitHub username must
   match) and sign the Publisher Agreement (avatar → Settings → Profile). Generate an access
   token (Settings → Access Tokens), create the namespace with
   `npx ovsx create-namespace putridparrot -p <token>`, and store the token as an `OVSX_PAT`
   secret on the `vscode-marketplace` environment, and set `OPENVSX_ENABLED` to `true`. The next
   `vscode-v*` release publishes with it.
2. Then: claim the `putridparrot` namespace by opening an issue at
   github.com/EclipseFdn/open-vsx.org, so versions show as verified. Once you own it, add a
   trusted publisher (Settings → Trusted Publishers: GitHub Actions, owner `putridparrot`,
   repository `loom`, workflow `ci.yml`, environment `vscode-marketplace`) and delete the
   `OVSX_PAT` secret. Without the secret, CI publishes with `--trusted-publishing`.

## Changes

See [CHANGELOG.md](CHANGELOG.md), which also lists what changed for anyone who built against 0.1.0.
