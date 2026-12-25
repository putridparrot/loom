# Changelog

## 0.15.0

See where each variable comes from, and find names that collide. Two changes to how a run behaves are marked **Changed**.

- **Changed:** a value given with `--set`, a variables file or user secrets is now kept by every built-in task that
  sets variables. `exec`, `http-request`, `json-peek`, `xml-peek`, `github-release` and `azure-keyvault-secret` used
  to replace it, as did `SetSecret`.
- **Changed:** two tasks with the same name, such as a plugin's and a built-in one, now stop only a workflow that uses the
  name; others run with a warning. So a new built-in task can't break a workflow that doesn't use it. The error says which
  classes they are and the plugin's file. `TaskRegistry` no longer throws when it's created, but when the name is looked up.
- `--dry-run` lists the variables each step sets, such as `build_version` under a `git-version` step.
- `--dry-run` reports variables whose value depends on timing, because steps with no order between them set the same
  name, and steps that replace a declared variable or parameter. It lists names set again in a fixed order. The exit
  code doesn't change.
- `--dry-run --json` prints the plan and what the dry run found as JSON, for editors and other tools: each target's steps,
  the variables they set, problems and collisions. A missing required parameter is listed rather than stopping it.
- `WorkflowContext.SetVariable`, for a task or inline step to set a variable unless the run was given a value for it.
- The packages include their documentation, so an editor shows it when you hover over a task or an option in
  a C# workflow, including which variables a task sets.
- A `pre-commit` hook with `restage` no longer fails when another program has a partly staged file open but
  lets others read it. If the file can't be read, the hook says which one and why, not "unexpected error".

## 0.14.0

`loom doctor`, which checks that a machine can run a workflow. No breaking changes.

- `loom doctor` checks that a machine has what a workflow needs, and says how to fix what's missing:
  the programs its steps run, the .NET SDK that `global.json` asks for, parameters without a value, git
  hooks that aren't installed, and a C# workflow on another version of Loom. `--target` checks what one
  target takes, and `--json` prints it for tools. A C# workflow has it too, as `--doctor`.
- `--dry-run` lists the programs its steps would run that this machine doesn't have. It doesn't change the exit code.
- `IRunsPrograms`, for a task to say which programs it runs. The built-in tasks do.

## 0.13.0

Releases from commit messages: check that they're conventional commits, and work out the version and
write the changelog from them, for each project in a repository if it has several. No breaking changes.

- `commit-message` checks that commit messages are conventional commits, such as
  `feat(api): add paging`: their type, scope and length. In a `commit-msg` hook it checks the message
  being committed; elsewhere, such as in a pull request's build, the commits since a branch or tag.
- `git-version` can go by the commit messages since the last tag: with `increment` set to
  `conventional`, a breaking change bumps major (minor before 1.0.0), `feat` minor and anything else patch.
- `git-version` can give each project in a repository its own version: `paths` and `project` count only
  the commits that change its files, or those of projects it references. Use a `tagPrefix` for each, such as `api/v`.
- `changelog-update` adds the conventional commits since the last release to the changelog's
  `Unreleased` section, grouped by type. Entries edited or deleted by hand stay that way when it runs again.
- `FileScope`, for a task that works on one project's files, by the same rules as `.Paths` and `.Project`.
- `ProcessRunOptions.OutputEncoding`, for a task that runs a program whose output isn't in the
  console's encoding.

## 0.12.0

Git hooks that run a workflow's targets, for only the files in a commit or push, and C# workflows
run with the `loom` command. No breaking changes.

- `loom run workflow.loom.cs --target test` runs a C# workflow, as `dotnet run workflow.loom.cs --
  --target test` does, without the `--`. The word `run` is optional for both kinds of workflow:
  `loom workflow.loom.cs`, `loom build.loom.json`. `dotnet run` still works and doesn't need the tool.
- Git hooks that run a workflow's targets: `.Hook("pre-commit", "lint")`, or `"hooks"` in JSON, then
  `loom hooks install` in each clone. Only the targets that the staged files, or the commits being
  pushed, affect run. Hooks already in `.git/hooks` still run first, and another tool's
  `core.hooksPath` isn't replaced without `--force`. `loom hooks list`, `run` and `uninstall` do the
  rest; `LOOM_HOOKS=0` turns them off, and they don't run in CI.
- In a hook, `$(hook.files)` gives a step the files its target is about, so a formatter does only
  those: `["prettier", "--write", "$(hook.files)"]`. `$(hook.message_file)` is the commit message's file.
- `.Hook("pre-commit", ["format"], restage: true)`, or `"restage": true` in JSON, adds what the targets
  change in the staged files to the commit. It stops the commit instead if a file they change also
  has changes that aren't staged.
- Several workflows in one repository can each have hooks: `loom hooks install web.loom.json api.loom.json`.
  Installing one keeps the others, and a change in one's folder doesn't run another's targets.
- Running a workflow whose git hooks aren't installed in this clone says so, except in CI.
- `--list --json` has the workflow's `hooks`.
- File patterns can have braces wherever Loom takes them: `**/*.{js,ts}` is `**/*.js` and `**/*.ts`. Before,
  one with braces silently matched nothing.

## 0.11.0

Running only what a change affects, for repositories with several projects: locally, in a pull
request build, or as a job per project. No breaking changes.

- Run only the targets a change affects. `.Paths("apps/web/**")` on a target, or `"paths"` in JSON,
  says which files it's about. `--affected-since origin/main` then runs the targets whose files
  changed since the branch split from `main`, the targets that depend on those, and whatever they
  need. The rest show as `not affected`, and `--dry-run` says why each target runs or doesn't.
  Uncommitted changes count except in CI (`--uncommitted`, `--no-uncommitted`). `--affected-files`
  takes the list of changed files from a file or standard input instead.
- `.Project("src/Api/Api.csproj")`, or `"project"` in JSON, does the same for a .NET project: its
  folder and those of the projects it references. `.AffectsEverything("global.json")`, or
  `"affectsEverything"` in JSON, lists files that affect every target; the workflow file and the
  files it includes always do. A JSON target that says nothing, in an included file in a subfolder,
  is about that folder.
- `--affected` does it for a pull request build in Azure Pipelines or GitHub Actions, comparing with
  the branch it would merge into. With `--list`, any of these options lists only the targets that
  would run, and `--list --json` says why each one would, so a pipeline can start a job for each. The
  README has a monorepo pipeline for both systems.

## 0.10.0

Targets that ask first, one block of output per target, matrix targets, and JSON projects that
share targets. No breaking changes.

- `.RequireConfirmation("Deploy $(version) to production?")` on a target, or `"confirm"` in JSON,
  makes Loom ask before running it. It asks before anything in the run starts, so answering no
  leaves nothing half done (exit code 130). Where nobody can answer, in CI or with input
  redirected, the run fails at once instead of waiting; `--yes` (`-y`) runs such targets without
  asking and logs that it did. `--list` marks them `[asks first]`, and `--dry-run` lists them.
- `--group-output` holds each target's log lines while it runs and prints them as one block when
  it finishes, so targets running at the same time don't interleave. In Azure Pipelines and GitHub
  Actions each block is a log group named after the target. It only holds lines when two targets
  could run at once. `.GroupOutput()` or `"groupOutput": true` makes it the default;
  `--no-group-output` turns it off for a run.
- Matrix targets: `.Matrix("test", m => m.Axis("framework", "net8.0", "net10.0").Axis("os", "linux",
  "windows"), (t, cell) => ...)` makes a target for every combination, such as `test-net8.0-linux`,
  and a `test` target that runs them all. The combinations run at the same time; `.Exclude(...)`
  leaves some out. In JSON, a target's `"matrix"` lists the axes and an optional `"exclude"`, and
  `$(matrix.framework)` is each combination's value anywhere in the target.
- `"include": ["../shared/dotnet.loom.json"]` in a JSON project takes in another file's variables,
  secrets, parameters and targets, so projects can share targets. Paths are relative to the
  including file, and includes can nest. The including file's variables and parameters win; a
  target defined twice, a missing file or an include that leads back to itself is an error. The
  README shows the C# equivalent, an extension method in a shared library.

## 0.9.0

Settings per environment, targets that take turns, layered config, and building and cleaning up
images in Azure Container Registry. One breaking change, for C# workflows only: `transform-config`'s
`Overlay` is now `Overlays`, a list.

- Settings per environment: when the run has an environment (`--environment staging`, or the
  workflow's own `environment` variable or parameter), Loom reads `loom.staging.json` or
  `loom.staging.env` from the working directory if one is there, in the same formats as
  `--variables`. `--set` and `--variables` win over it; it wins over user secrets, environment
  variables and defaults. The log and `--dry-run` say which file was read.
- `.Exclusive("database")` on a target, or `"exclusive": ["database"]` in JSON, names a shared
  resource it needs to itself: targets naming the same one never run at the same time, while
  everything else still runs alongside. A target holds its resources from when its dependencies
  finish until its finally steps have run; waiting is logged, and `--list` and `--dry-run` show
  who shares what.
- `transform-config` takes several overlays, merged in order so a later one wins: for example the
  environment's settings, then a developer's own. `optionalOverlays` skips one that isn't there.
  `keyPaths` reads an overlay key such as `"Logging:LogLevel:Default"` as a path into nested
  objects, as ASP.NET Core does; it's off by default, since keys such as URLs can hold a colon.
  **Breaking, C# only:** the property is now `Overlays`, a list:
  `Overlays = ["appsettings.$(environment).json"]` in place of `Overlay = "..."`. In JSON,
  `"overlay"` still takes one file as a string, or several as an array.
- `acr-build` (in `LoomRunner.Tasks.Azure`) builds an image in an Azure Container Registry and
  pushes it there (`az acr build`), so the agent needs no Docker daemon and no `acr-login`. It
  takes tags, the Dockerfile, build arguments, a target and a platform as `docker-build` does,
  plus `secretBuildArgs`, which ACR keeps out of its build log, and `noPush` to only check that
  the image builds. ACR's build log is streamed into the step's.
- `acr-clean-tags` (in `LoomRunner.Tasks.Azure`) deletes old tags from ACR repositories: it keeps
  the newest `keep` and any matching `keepTags` (such as `latest` or `v*`), and deletes the rest
  that are older than `olderThanDays`. It removes tags by default; `deleteImages` also deletes an
  image once all its tags are going, never one with a tag being kept. `dryRun` lists what would
  go without changing anything.
- README: pushing to an Azure Artifacts feed from Azure Pipelines with `nuget-push`, signed in by
  `NuGetAuthenticate@1`, and the feed permission the build identity needs.

## 0.8.0

Reporting in CI: test results, coverage and the run itself, where Azure Pipelines and GitHub
Actions show them, with no extra pipeline steps.

- `dotnet-test` with `publishResults` publishes each project's results, failed or not: the Tests
  tab in Azure Pipelines (`##vso[results.publish]`), and a table of passed, failed and skipped
  tests, naming the failures, on the run's summary page. Every run, CI or not, logs the counts. It
  adds a `trx` logger unless one is given, and by default writes each project's results to a
  folder of its own under `TestResults`.
- `dotnet-test` with `publishCoverage` collects code coverage (Coverlet's `XPlat Code Coverage`
  unless `collect` names a coverage collector), merges every project's Cobertura files line by
  line into one report, `coverageReport`, and publishes it: the Code Coverage tab in Azure
  Pipelines (`##vso[codecoverage.publish]`), and a table of line and branch coverage per assembly
  on the run's summary page. Every run logs the totals. `minimumCoverage` fails the step when line
  coverage is below it.
- The run's summary page works in both CI systems: GitHub Actions' job summary, and in Azure
  Pipelines a `Loom.md` uploaded when the run finishes (`##vso[task.uploadsummary]`), failed or
  not, shown on the run's Extensions tab. Azure's needs an agent to upload to, so `--ci azure` on
  a developer's machine writes none.
- Every run under CI adds its own table to that summary when it finishes: the targets that ran,
  each one's result and time, and the steps that failed (and failed but were allowed to) with
  their errors. `--no-ci-summary`, `.CiSummary(false)` or `"ciSummary": false` leaves it out.
- `ci-build-tag` tags the Azure Pipelines run (`##vso[build.addbuildtag]`), e.g. with the version
  or `release`, to filter runs and trigger release pipelines. Elsewhere it logs why it did nothing.
- Tasks of your own can do all of this through `WorkflowContext`: `PublishCiTestResults(files,
  title)`, `PublishCiCoverage(file)`, `AppendCiSummary(markdown)` and `AddCiBuildTag(tag)`. Each
  returns false when the CI system has nowhere to put it.
- A new sample,
  [`samples/azure-devops`](https://github.com/putridparrot/loom/tree/main/samples/azure-devops):
  an Azure DevOps pipeline and the workflow it runs, which versions, builds and tests a solution,
  publishing its results and coverage, then pushes an image to Azure Container Registry as a
  service principal, with a build secret from Key Vault.
- Fixed: markdown added with `AppendCiSummary` now has secret values redacted, as the log does.

## 0.7.0

- Secrets can stay off the command line. `--variables <file>` sets variables and parameters from
  a `.json` file or `.env` lines, as `--set` would (repeatable; `--set` wins, then the later
  file). `.WithUserSecrets(id)`, or `"userSecretsId"` in JSON, reads the values that
  `dotnet user-secrets set <name> <value> --id <id>` stores in your user profile; they are always
  redacted, and win over a parameter's environment variable and default but not over `--set` or
  `--variables`.
- `ci-build-number` sets the pipeline run's build number, e.g. to `$(build_version)` from
  `git-version`: in Azure Pipelines the run's name and `$(Build.BuildNumber)`. Elsewhere it logs
  that there is nothing to set. The number is checked against Azure Pipelines' rules wherever it
  runs. Tasks can do the same with `WorkflowContext.SetCiBuildNumber`, and read
  `WorkflowContext.CiSystem`.
- A new package, `LoomRunner.Tasks.Azure`, built into the CLI, with tasks that run the Azure CLI.
  `acr-login` logs Docker in to an Azure Container Registry with a short-lived token from
  whoever `az` is signed in as, so no registry password is stored; the token never reaches the log
  or a command line. `azure-login` signs `az` in as a service principal with a client secret, a
  certificate or a federated token (workload identity federation), passing a secret or token to
  `az` in a temporary file rather than on the command line.
- `azure-keyvault-secret`, also in `LoomRunner.Tasks.Azure`, reads a secret from Azure Key Vault
  into a variable as whoever `az` is signed in as. The variable is made a secret, declared or not,
  so the value is redacted from before it is set.
- `WorkflowContext.SetSecret(name, value)` sets a variable and makes it a secret, for a task that
  fetches one. `TaskHarness.IsSecret(name)` says whether a variable is a secret, including one the
  task made. A variable made secret during the run is exported to CI as a secret.

## 0.6.0

- `xml-peek` reads one value from an XML file by XPath into a variable (an element's text, an
  attribute, or a computed value such as `count(...)`). It fails when the XPath matches more than
  one node, or none unless `default` is given.
- `xml-poke` sets every node an XPath matches, keeping the file's whitespace, line endings,
  encoding and byte order mark; it fails when nothing matches unless `failIfNotFound` is false.
  Both take `namespaces` as `prefix=uri` items, and refuse a file with a DTD.
- `json-peek` and `json-poke` do the same for JSON files, by a path such as
  `Logging.LogLevel.Default`, `items[0]` or `['key.with.dots']`. `json-poke` changes only the
  value's own text, so comments and layout are kept; a number or `true`/`false` stays one, and
  `asJson` writes an object, array or `null`.
- `release-notes` reads a version's section from a Keep a Changelog style `CHANGELOG.md` and sets
  `release_version`, `release_date` and `release_notes`, optionally writing the notes to a file
  (`notesFile`). Without `version` it reads the latest release; with one, such as
  `$(git_version)`, it fails when the changelog has no section for it.
- A new package, `LoomRunner.Tasks.GitHub`, with `github-release`: creates a GitHub release for a
  tag (title, notes or a notes file, GitHub's generated notes, draft, pre-release) and uploads
  files matching glob patterns as its assets. In GitHub Actions the repository, token and API
  address default to the run's own. Inputs and files are checked before anything is sent; an
  existing release for the tag is an error unless `allowExisting`, which updates it and replaces
  assets with the same names. Built into the `loom` CLI.
- `http-request` sends one HTTP request (a webhook, a deployment API call) and fails unless the
  status is expected (`expectedStatus`, default any 2xx). It takes `method` (default POST with a
  body, GET without), `headers`, `body` or `bodyFile` and `contentType`, and captures the response
  with `captureBodyAs` and `captureStatusAs`. A failure quotes the start of the response unless
  it's captured into a secret, and never quotes a header's value.
- `git-version` works out a SemVer version for any commit from the nearest release tag: a tagged
  commit gets the tag's version, and commits after `v1.2.0` get `1.2.1-alpha.N` (or `1.3.0-...`
  with `increment: minor`); after a pre-release tag such as `v2.0.0-rc.1`, `2.0.0-rc.1.N`. It sets
  `build_version`, `build_version_core`, `build_prerelease`, `build_height` and `build_tag`, with
  optional `buildMetadata` and `prereleaseLabel`. A shallow clone is an error unless
  `allowShallow`, since the commit count would be wrong.
- The website, and the JSON schema with it, moved to https://loomrunner.com: point `$schema` at
  `https://loomrunner.com/schema/loom.schema.json`. The old `putridparrot.github.io/loom` address
  redirects there. The packages' project URL is the website now.
- Each release now has a GitHub release with its notes from this changelog and the packages
  attached, made by Loom's own `release-notes` and `github-release` tasks. Builds between
  releases are packed as pre-releases (`0.6.1-alpha.N`) by `git-version`, so they can't be
  mistaken for a release.

## 0.5.0

- Tasks start programs through `IProcessRunner`, held by `WorkflowContext.Processes`, so a test
  can swap in a fake that records each command and returns scripted exit codes and output.
  Real processes remain the default (`SystemProcessRunner`), so existing tasks and plugins work
  unchanged. `ProcessRunner.RunCheckedAsync` goes through it, as does the new
  `ProcessRunner.RunAsync(context, ...)` overload, which returns the exit code unchecked.
  `Workflow.WithProcessRunner` sets the fake for a whole C# workflow.
- Loom's own tests of `dotnet test`, `dotnet build`, `dotnet format` and the Docker tasks now use
  a fake, so the Docker tasks' run paths are tested without Docker installed.
- A new package, `LoomRunner.Testing`, for testing tasks with any test framework. `TaskHarness`
  runs a task as a workflow step would: inputs (with `$(name)` expanded), list inputs, variables,
  secrets (redacted from the log) and a working directory. Afterwards a test checks
  `harness.Logger` (a `RecordingLogger`), `harness.Variables` and `harness.Processes`, a
  `FakeProcessRunner` that records each command and answers with scripted exit codes and output.
  The sample plugin has tests using it (`samples/plugin-tests`).
- `docker-build`: a `secrets` input passes build secrets with `--secret`, for
  `RUN --mount=type=secret` in the Dockerfile, so a token used during the build isn't kept in the
  image. Items are `id=...,env=...`, `id=...,src=...`, or `id=...,value=$(variable)`, whose value
  reaches docker through an environment variable rather than the command line. A build argument
  that holds a secret's value now logs a warning.

## 0.4.0

- `exec`: `captureStderrAs` stores the trimmed standard error in a variable (kept out of the log
  when the variable is a secret), and `logOutput: false` keeps the program's output, both streams,
  out of the log while still letting it be captured.
- `--log-file <file>` writes the run's full log, debug entries included, to a file while the
  console stays at its usual level. Secrets are redacted in both; an existing file is replaced.
- The debug log (`--verbose`, and the log file) records each command a task runs, its working
  directory, exit code and duration, and the names of environment variables set for it.
- `--graph` prints the targets and their dependencies as a Mermaid flowchart, marking the default
  target; with `--target`, only what that run would include.

## 0.3.0

- Every built-in task describes itself and its inputs. `loom tasks` lists the tasks with what each
  does, and `loom tasks <task>` shows one task's inputs: their kind, whether they're required, and
  what they do.
- The JSON schema carries the descriptions, so editors show them on hover and in completion.
- Plugin tasks can do the same with `[TaskDescription]` and `[TaskInput(Description = ...)]`.
- `--dry-run` checks the steps it would run: missing required inputs, unknown inputs, and
  `$(name)` references nothing defines. It lists what it finds and exits with 1 when a real run
  would fail. A task that sets variables declares them with `ISetsVariables`, as `exec` and
  `git-info` now do; what an inline step might set is listed as unknown until run.
- A new package, `LoomRunner.Templates`: `dotnet new loom` writes a `workflow.loom.cs` with `build`,
  `test` and `pack` targets for the solution in the current directory (or `--solution`).

## 0.2.1

- The NuGet packages have an icon (`assets/icon.png`, drawn by `assets/make-icon.ps1`).
- `git-info`: a release tag needs a digit after its prefix, so with the default `v` prefix a tag
  like `vscode-v1.0.0` no longer sets `git_version` (it used to give `scode-v1.0.0`).

## 0.2.0

The first release on nuget.org, as `LoomRunner.Core`, `LoomRunner.Tasks`, `LoomRunner.Tasks.DotNet`,
`LoomRunner.Tasks.Git` and `LoomRunner.Cli`.

### Workflows

- One engine for C# workflows (`*.loom.cs`) and JSON projects (`*.loom.json`, run with `loom run`).
- Targets with dependencies, run in parallel where they can be; `--max-parallel` limits how many steps run at once.
- Retries with an optional growing delay, timeouts, and Ctrl+C handling (exit code 130).
- Conditions on targets and on single steps; steps that are allowed to fail.
- Finally steps that always run, on a target or the whole workflow.
- Parameters, required or with a default, optionally read from environment variables, and
  required only by the targets that need them (`.Requires(...)`).
- Variables whose values use other variables; `$$(name)` for the literal text `$(name)`.
- Secrets redacted from every log line, including output of the programs that tasks run.
- Incremental targets, skipped when their inputs, outputs and steps haven't changed.
- `--dry-run`, `--list`, `--help`, an end-of-run summary and a JSON run report (`--report`).
- `--list --json`: the targets and parameters as JSON, for editors and other tools.
- `loom schema` writes a JSON schema for `*.loom.json`, generated from the registered tasks
  (plugins included), for completion and validation in editors. The built-in tasks' schema is
  published at `https://putridparrot.github.io/loom/schema/loom.schema.json`. Task authors mark
  required or renamed inputs with `[TaskInput]`.
- `--target` more than once, `--skip <target>` and `--no-deps`, to choose exactly what runs.
- Azure Pipelines and GitHub Actions annotations and log groups, detected automatically.
- `ExportToCi(...)` (JSON `exportToCi`) hands variables to later pipeline steps, through
  `GITHUB_OUTPUT` or `task.setvariable`, with secrets masked.

### Tasks

- .NET: `dotnet-restore`, `dotnet-build`, `dotnet-test` (with loggers, a results directory and
  coverage collection), `dotnet-format`, `dotnet-tool-restore`, `dotnet-pack`, `dotnet-publish`,
  `nuget-push`. Each sets `DOTNET_NOLOGO=1` unless it is already set.
- Files: `copy-files`, `delete-files`, `clean-directory`, `zip`, `unzip`, `replace-in-file`.
- Config: `transform-config`, `render-template`.
- Docker: `docker-build`, `docker-login`, `docker-push`, `docker-compose-up` (waits for healthy
  services), `docker-compose-down`.
- Git: `git-clone`, `git-checkout`, `git-info`, `git-tag`, `git-push`.
- Other: `exec` (with standard input and accepted exit codes), `wait-for-http`, and
  `download-file` (with an optional SHA-256 check).
- Typed options in C#; JSON inputs are checked, and an unknown one is an error.
- Plugins: load your own tasks into `loom` from a folder.

### If you used 0.1.0 from source

0.1.0 was never published to nuget.org, but if you built against it:

- Every built-in task now rejects an input it doesn't have, instead of ignoring it.
- List inputs are no longer split on commas. `"tag": "app:1, app:latest"` is now one tag
  containing a comma; write `"tag": ["app:1", "app:latest"]`. The same goes for
  `buildArgs` and `dotnet-test`'s `project`.
- `exec`'s `arguments` string is split as before; an array is passed through unsplit.
- In C#, prefer properties over `.Input(...)`. `ForEach` has an overload that creates a task
  per item (`item => new DotNetTestTask { Projects = [item] }`) for options that vary by item.
- A `*.loom.json` input can now be a number or `true`/`false` as well as a string.
- `loom run` uses the same engine and options as a C# workflow. `--task <name>` is replaced
  by `--step <name>`, which matches a step's display name or its task name. `--dry-run`
  prints the plan in waves, and log lines are named after the project instead of `loom`.
- An unknown task in a `*.loom.json` file fails before any step runs, not when it is reached.
- `WorkflowRunner` is gone: run a project with
  `Workflow.FromProject(project, taskRegistry).RunAsync(options, logger)`, which returns an exit
  code instead of throwing.
- Ctrl+C now gives exit code 130 even when a step fails because its child process was stopped
  (before, a C# workflow could return 1).
- A run now ends with a summary of each target's outcome and duration.
- A C# workflow accepts `--list` and `--help`/`-h` (before, they were "Unexpected argument").
- The package IDs are now `LoomRunner.*`. Change `#:package Loom.Core@0.1.0` to
  `#:package LoomRunner.Core@0.2.0`, and the same for `PackageReference`s. Namespaces are unchanged.
- `RunArguments.AzureDevOps` is replaced by `RunArguments.Ci` (`CiSystem.AzurePipelines`,
  `GitHubActions` or `None`; null detects it). `--ado`/`--no-ado` still work.
- A workflow's console log lines are `HH:mm:ss info: message`, without the workflow name and
  `[0]` event ID. Loom.Core no longer depends on `Microsoft.Extensions.Logging.Console`.
- When targets can run at the same time, a step's log lines start with `[target]` (and the step,
  in a `.Parallel()` target), including lines a custom logger receives. Anything that matches
  log text exactly may need updating.
- A program a task runs no longer reads the console's standard input: it gets `StandardInput`,
  or end-of-input. A command that prompted and waited for an answer now gets end-of-input and
  usually fails; give the answer with `exec`'s `standardInput`, or the program's own
  non-interactive flag.
- `ProcessRunner.RunCheckedAsync` returns the exit code (`Task<int>`), and a non-zero one is
  success when it is in `ProcessRunOptions.SuccessExitCodes`.
- A variable's value (`.WithVariable`, `.WithSecret`, a parameter's default, JSON `"variables"`)
  now has its `$(name)` tokens expanded. A value that was meant to keep `$(name)` as text needs
  `$$(name)`. Values from `--set` and environment variables are still used as they are.
- The `LoomProject` model's properties have `set` accessors instead of `init`.
