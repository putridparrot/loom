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

Built-in tasks cover the workflow this was built for: switching `appsettings`/
`local.settings.json` between environments (a JSON overlay-merge), rendering arbitrary
text config from a template (Scriban) when the change is more than a few key overrides,
building/testing .NET projects, cloning/checking out git repos, and building a Docker
image. For anything without a dedicated task yet (helm, kubectl, az, a deploy script),
`exec` runs it directly as a plain external command — the same escape hatch an inline step
is, just for a whole external program instead of C#. Tasks are grouped by domain into their
own project — `Loom.Tasks.DotNet`, `Loom.Tasks.Git` — rather than piled into one, so "every
git task" (or every .NET task, or every domain you add later) lives in exactly one place.

Beyond running steps, Loom handles the things a real CI pipeline needs: independent
targets run concurrently on their own; a flaky step can retry; secret values are redacted
from logs; failures show up as proper annotations in Azure Pipelines; `--dry-run` shows
the plan without executing it; and `Loom.Core`/`Loom.Tasks` are ordinary NuGet packages
(`Loom.Cli` a `dotnet tool`), so other repos can depend on Loom without checking out its
source.

## Layout

```text
Loom.slnx
nuget.config          points restores (including #:package in a *.loom.cs) at local-packages/ + nuget.org
src/
  Loom.Core/   ITask, WorkflowContext/StepContext, the fluent Workflow builder, variable
               expansion, secrets redaction, Azure DevOps logging, the plugin loader, plus
               the JSON project-file model (LoomProject, WorkflowRunner)
  Loom.Tasks/         transform-config, render-template (Scriban), docker-build, exec
  Loom.Tasks.DotNet/  dotnet-build, dotnet-test
  Loom.Tasks.Git/     git-clone, git-checkout
  Loom.Cli/    the "loom" console app for the JSON project-file format (packs as a dotnet tool)
tests/
  Loom.Core.Tests/
  Loom.Cli.Tests/
  Loom.Tasks.Tests/
  Loom.Tasks.DotNet.Tests/
  Loom.Tasks.Git.Tests/
samples/         appsettings files, a Scriban template, a demo Dockerfile, and a scaffolded
                 Helm chart, all used by workflow.loom.cs
samples/consumer/   a separate mini-workflow using #:package instead of #:project, proving
                    Loom works when consumed like any other NuGet-packaged dependency
samples/plugin/   a real plugin task (LoomSamplePlugin.csproj, references only the Loom.Core
                  package) plus a demo.loom.json that runs it via loom's default plugin folder
local-packages/   packed .nupkg output (contents gitignored; recreated by `dotnet pack`)
workflow.loom.cs   example workflow (also used to build/test/package Loom itself)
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
    .Target("transform", t => t.Step("Switch appsettings to $(environment)", new TransformConfigTask(), s => s
        .Input("source", "src/MyApp/appsettings.json")
        .Input("overlay", "src/MyApp/appsettings.$(environment).json")
        .Input("output", "dist/appsettings.json")))
    .Target("build", t => t.Step("Build", new DotNetBuildTask(), s => s.Input("project", "src/MyApp/MyApp.csproj")))
    .Target("test", t => t
        .DependsOn("build")
        .Step("Test", new DotNetTestTask(), s => s.Input("project", "tests/MyApp.Tests/MyApp.Tests.csproj")))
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

- `#:project` pulls in as many task projects (or your own libraries) as a workflow needs,
  without a `.csproj` of its own — `dotnet-build`/`dotnet-test` come from `Loom.Tasks.DotNet`,
  `git-clone`/`git-checkout` from `Loom.Tasks.Git`, the rest from `Loom.Tasks` itself; add
  a line only for the ones a given workflow actually uses.
- `.WithVariable(key, value)` sets a default; `--environment` / `--set key=value` on the
  command line override it. Any step's display name or `Input(...)` value can reference
  a variable with `$(name)`.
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
  unexpected failed (its stack trace is logged), `130` if the run was cancelled (Ctrl+C) —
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
    .Step("Lint C#", new ExecTask(), s => s.Input("command", "dotnet").Input("arguments", "format --verify-no-changes"))
    .Step("Lint Helm chart", new ExecTask(), s => s.Input("command", "helm").Input("arguments", "lint samples/chart")))
```

### Running a step over a collection: `.ForEach(...)`

`.ForEach(items, displayName, task, configure)` adds one step per item instead of one step
that loops internally - each generated step is a first-class step: it shows up on its own
in `--dry-run`, can be targeted individually with `--step`, gets its own retry count, and
(combined with `.Parallel()`) runs concurrently with its siblings. `workflow.loom.cs`'s
`test` target uses it to run `dotnet-test` once per project:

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
        new DotNetTestTask(),
        (project, s) => s
            .Input("project", project)
            .Input("configuration", "Release")
            .Input("noBuild", "true")))   // "build" already built it
```

```text
$ dotnet run workflow.loom.cs -- --target test --dry-run
Wave 1:
  [build] Capture .NET SDK version
  [build] Build Loom.slnx (SDK $(dotnet_sdk_version))

Wave 2:
  [test] (steps run in parallel) Test Loom.Core.Tests
  [test] (steps run in parallel) Test Loom.Cli.Tests
  [test] (steps run in parallel) Test Loom.Tasks.Tests
  [test] (steps run in parallel) Test Loom.Tasks.DotNet.Tests
  [test] (steps run in parallel) Test Loom.Tasks.Git.Tests

$ dotnet run workflow.loom.cs -- --target test --step "Test Loom.Tasks.Tests"   # just one project
```

There are also `ForEach` overloads for inline C# instead of an `ITask` (matching `.Step`'s
`Action<StepContext>`/`Func<StepContext, CancellationToken, Task>` shapes), and `dotnet-test`
itself separately accepts a comma-separated `project` list for the simple case where you
don't need per-project retries, filtering, or parallelism - just "run these together":

```csharp
.Step("Run all tests", new DotNetTestTask(), s => s.Input("project", "tests/A.csproj,tests/B.csproj"))
```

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
    .Step("Build sample docker image", new DockerBuildTask(), s => s.Input("tag", "myapp:$(environment)")))
```

```sh
dotnet run workflow.loom.cs -- --target docker                                    # runs it
dotnet run workflow.loom.cs -- --target docker --set build_reason=PullRequest      # skips it, exit code 0
```

A condition that throws (e.g. reading a variable that doesn't exist) fails its target.
`--dry-run` reflects this too — a skipped target shows as `(skipped: condition not met)`
without listing its steps. `.When(...)` is target-level only (there's no per-step
equivalent); for a single step that needs to be conditional, put an early return at the
top of an inline step instead: `.Step(name, ctx => { if (!condition) return; ... })`.
`Workflow.When(...)` sets a condition on the implicit "default" target the same way, for
workflows with no named targets.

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

### Retries

Pass `retries` to `.Step(...)` for a step that's allowed to fail a few times before it's
treated as a real failure — a network-dependent step like pulling a base image is the
usual case:

```csharp
.Step("Build image", new DockerBuildTask(), s => s.Input("tag", "myapp:$(environment)"), retries: 2)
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
.Step("Build image", new DockerBuildTask(), s => s.Input("tag", "myapp:$(environment)"), retries: 2, timeout: TimeSpan.FromMinutes(5))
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
captured output out of the log (stderr is still logged), and the value is redacted once it's set:

```csharp
.WithSecret("access_token")
.Step("Get token", new ExecTask(), s => s
    .Input("command", "az")
    .Input("arguments", "account get-access-token --query accessToken -o tsv")
    .Input("captureStdoutAs", "access_token"))
```

A custom task that produces a secret should set the variable before logging anything that
contains it; `context.Workflow.IsSecret(name)` says whether a variable was declared secret. For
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
.Step("Capture .NET SDK version", new ExecTask(), s => s
    .Input("command", "dotnet")
    .Input("arguments", "--version")
    .Input("captureStdoutAs", "dotnet_sdk_version"))
.Step("Build ($(dotnet_sdk_version))", new DotNetBuildTask(), s => s.Input("project", "MyApp.csproj"))
```

`exec`'s `captureStdoutAs` input (shown above) is the built-in way to turn a command's
output into a variable — the same shape as ADO's `##vso[task.setvariable]` or GitHub
Actions' `$GITHUB_OUTPUT`, for things like a computed version number or a git SHA that
later steps need. A custom task or inline step can do the same thing directly:
`ctx.Workflow.Variables["key"] = value;`. `workflow.loom.cs`'s `build` target does exactly
the `dotnet --version` example above.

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
```

### Defining your own task inline

Any `ITask` can be declared in the same file as the workflow that uses it (see
`ArchiveTask` in `workflow.loom.cs`):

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

Promote it to `Loom.Tasks` only once it's actually reused across projects.

### Two ways to transform config: `transform-config` vs. `render-template`

- **`transform-config`** does a structural JSON overlay-merge (`source` + `overlay` ->
  `output`, nested objects merge, everything else - arrays included - is replaced by the
  overlay). Keys match ignoring case. `output` is required: writing over `source` would
  leave one environment's values behind when you switch to another. Best when
  the file is JSON and the per-environment change is "only override these few keys" —
  `appsettings.json` / `local.settings.json`.
- **`render-template`** renders a [Scriban](https://github.com/scriban/scriban) template
  (`{{ variable }}`, `{{ if }}`/`{{ else }}`, `{{ for }}` loops, string/array functions)
  against every variable the workflow knows about — every `.WithVariable(...)` default and
  every `--environment`/`--set` override, whatever the file's format (XML, YAML, `.env`,
  anything text-based). Use it when the shape of the output actually needs to change
  per-environment, not just a handful of values. A variable the template uses but the workflow
  doesn't define is an error; set the `allowUndefined` input to `true` to render it as empty text.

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
  expansion on their `template`/`source`/`overlay`/`output` *paths* (e.g.
  `dist/web.$(environment).config`) — only the template's own *content* uses Scriban's
  `{{ }}` syntax.

### Git: cloning a repo as part of a pipeline

**`git-clone`** (from `Loom.Tasks.Git`) runs `git clone`:

```csharp
.Step("Clone dependency", new GitCloneTask(), s => s
    .Input("repository", "https://github.com/example/dependency.git")  // required
    .Input("destination", "dist/dependency")   // optional; git infers a name from the URL if omitted
    .Input("branch", "release/2.0")            // optional
    .Input("depth", "1")                       // optional shallow clone
    .Input("submodules", "true"))              // optional, default "false"
```

**`git-checkout`** switches an already-cloned repo to a different ref, or creates a new
local branch off the current one:

```csharp
.Step("Switch branch", new GitCheckoutTask(), s => s
    .Input("directory", "dist/dependency")   // optional, default "." (the workflow's own working directory)
    .Input("ref", "main")                    // required: a branch, tag, or commit
    .Input("createBranch", "true"))          // optional, default "false" - git checkout -b
```

`workflow.loom.cs` wires both up as a standalone `git` target (`--target git`, not part of
`all`, since it needs network access to a real remote) that clones a small public demo
repo and creates a local branch off it.

### Building a Docker image, and running tools that don't have a task yet

**`docker-build`** runs `docker build` with a familiar shape:

```csharp
.Step("Build image", new DockerBuildTask(), s => s
    .Input("dockerfile", "samples/Dockerfile")   // default: "Dockerfile"
    .Input("context", "samples")                 // default: "."
    .Input("tag", "myapp:$(environment)")        // required; comma-separated for multiple -t flags
    .Input("target", "runtime")                  // optional multi-stage build target
    .Input("platform", "linux/amd64")             // optional
    .Input("buildArgs", "APP_VERSION=$(environment),GIT_SHA=$(git_sha)")  // optional, comma-separated KEY=VALUE
    .Input("noCache", "true"))                    // optional, default "false"
```

**`exec`** is the escape hatch for anything else — helm, kubectl, az, a deploy script,
whatever doesn't have (or doesn't need) a dedicated task:

```csharp
.Step("Lint Helm chart", new ExecTask(), s => s
    .Input("command", "helm")
    .Input("arguments", "lint samples/chart")     // split into argv the way a shell would;
    .Input("workingDirectory", "."))              // "--set image.tag=\"1.2.3 rc1\"" stays one argument
```

`arguments` is one string, split by `CommandLineTokenizer` the way a shell would — spaces
separate arguments, and a double-quoted segment keeps its spaces as a single argument (so
values containing spaces don't get split apart). Variables are substituted *after* splitting,
so `$(message)` is always part of a single argument whatever its value contains (an empty one
becomes an empty argument); to pass several arguments, write them out separately.
On Windows, a bare command that isn't an `.exe` is also looked up on `PATH` as a `.cmd`/`.bat`
(`npm`, `az`, ...); arguments containing `"`, `%` or a line break are rejected for those,
because cmd.exe can't pass them through safely. `workingDirectory` is optional and
relative to the workflow's own working directory.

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
    { "task": "dotnet-test", "inputs": { "project": "tests/MyApp.Tests/MyApp.Tests.csproj" } }
  ]
}
```

A property Loom doesn't recognize, such as a misspelled `"retries"`, is an error (`"$schema"`
is allowed at the top level, for editors).

```sh
dotnet run --project src/Loom.Cli -- tasks
dotnet run --project src/Loom.Cli -- run myapp.loom.json --environment staging
```

```text
loom run <project-file> [options]   Run a workflow defined in a *.loom.json project file
loom tasks [--plugins <dir>]        List registered task names (built-in and plugin)
loom --help                         Show usage

Options for 'run':
  --environment <name>         Shorthand for --set environment=<name>
  --set <key=value>            Override or set a project variable (repeatable)
  --task <task-name>           Run only steps that use this task
  --working-directory <dir>    Base directory for relative paths (default: the project file's directory)
  --verbose                    Enable debug-level logging
  --dry-run                    Print the resolved step list without executing anything
  --ado / --no-ado             Force Azure Pipelines logging commands on/off (default: auto-detect via TF_BUILD)
  --plugins <dir>               Extra directory to scan for plugin task assemblies (repeatable)
```

Built-in tasks are added by implementing `ITask` in whichever domain project it belongs
to — `Loom.Tasks`, `Loom.Tasks.DotNet`, `Loom.Tasks.Git`, or a new one for a new domain —
and registering it in that project's own `AddXyzTasks()` extension method; `Loom.Cli`
calls all of them (`AddLoomBuiltInTasks().AddDotNetTasks().AddGitTasks()`), so every
domain's tasks are still available out of the box, just organized by project instead of
piled into one. Adding a task this way requires Loom's own source, though. For a task you
want to add *without* it, see plugins, next.

### Plugins: adding a task without Loom's source

A JSON project references a task by name (`"task": "my-custom-task"`), so unlike the
fluent workflow — where you can always just `#:package`/`#:project` a task's assembly and
write `new MyCustomTask()` — there's no way to add one from outside Loom's own source,
unless the `loom` CLI can find it itself. That's what plugins are: a class implementing
`ITask`, built against nothing but the `Loom.Core` package, dropped into a directory as a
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
#   greet (plugin)
#   ...
```

`samples/plugin/` is a complete, real example: `LoomSamplePlugin.csproj` is an ordinary
class library with a single `PackageReference` to `Loom.Core` (resolved from the "local"
feed the same way `samples/consumer/` resolves the whole package - see
[Packaging](#packaging-and-using-loom-from-another-repo) below) and one task,
`GreetingTask`. It builds straight into `samples/plugin/loom-plugins/LoomSamplePlugin/`
(its `OutputPath`), so the demo is just:

```sh
dotnet build samples/plugin/LoomSamplePlugin.csproj
dotnet run --project src/Loom.Cli -- run samples/plugin/demo.loom.json
```

A collision between a plugin task's name and a built-in (or another plugin's) is the same
error as two identically-named built-in tasks — a `TaskRegistry` will refuse to start
rather than silently pick one. An assembly that fails to load, or a type that fails to
instantiate, is logged as a warning and skipped rather than failing the whole run - one
broken plugin doesn't take every other task down with it.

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

## Using from Azure DevOps

Loom needs no special pipeline task — call it like any other CLI step:

```yaml
steps:
  - task: UseDotNet@2
    inputs:
      version: '10.x'   # match the SDK in your global.json
  - script: dotnet run workflow.loom.cs -- --environment $(environment)
    displayName: 'Run Loom workflow'
```

Every Azure Pipelines agent sets the `TF_BUILD` environment variable, and Loom checks for
it automatically: a step failure or a skipped target emits an
[`##vso[task.logissue]`](https://learn.microsoft.com/azure/devops/pipelines/scripts/logging-commands)
logging command alongside the normal log line, so it shows up as a proper annotation in
the pipeline UI instead of being just another line of console text. `--ado`/`--no-ado`
force it on or off if you need to override the auto-detection (e.g. to see what the
annotations look like when testing locally).

## Packaging and using Loom from another repo

`workflow.loom.cs`'s `#:project ../src/Loom.Core/...` only works when the consuming file
sits next to a checked-out copy of Loom's source, which is fine for this repo building
itself but not for reuse elsewhere. `Loom.Core` and every task project (`Loom.Tasks`,
`Loom.Tasks.DotNet`, `Loom.Tasks.Git`) are ordinary packable class libraries and `Loom.Cli`
packs as a `dotnet tool` (`PackAsTool`), so a real release means publishing them as NuGet
packages and referencing them by id/version instead — pack only the ones a consumer
actually needs (a workflow using just git tasks needs `Loom.Core` + `Loom.Tasks.Git`, not
all four):

```sh
dotnet pack src/Loom.Core/Loom.Core.csproj -c Release -o local-packages
dotnet pack src/Loom.Tasks/Loom.Tasks.csproj -c Release -o local-packages
dotnet pack src/Loom.Tasks.DotNet/Loom.Tasks.DotNet.csproj -c Release -o local-packages
dotnet pack src/Loom.Tasks.Git/Loom.Tasks.Git.csproj -c Release -o local-packages
dotnet pack src/Loom.Cli/Loom.Cli.csproj -c Release -o local-packages
```

`nuget.config` at the repo root points at `local-packages/` (plus nuget.org) so those packed
versions resolve locally without needing a real feed yet. `samples/consumer/workflow.loom.cs`
is a self-contained proof this works — it's what a *different* repo's workflow file would
look like, using `#:package` instead of `#:project`:

```csharp
#:package Loom.Core@0.1.0
#:package Loom.Tasks@0.1.0

using Loom.Core;
using Loom.Tasks;

return await new Workflow("ConsumerApp")
    .WithVariable("environment", "dev")
    .Step("Switch appsettings to $(environment)", new TransformConfigTask(), s => s
        .Input("source", "appsettings.json")
        .Input("overlay", "appsettings.$(environment).json")
        .Input("output", "appsettings.generated.json"))
    .RunAsync(args);
```

```sh
cd samples/consumer
dotnet run workflow.loom.cs -- --environment staging
```

To actually publish for other repos/teams to use, push the packed `.nupkg` files to a real
feed (nuget.org, an Azure Artifacts feed, GitHub Packages, ...) and point `nuget.config`'s
`local` source at that feed's URL instead of a local folder — nothing else about the
consuming workflow file changes. `Loom.Cli` being a `dotnet tool` means it can also be
installed directly: `dotnet tool install -g Loom.Cli` gives you a global `loom` command.
