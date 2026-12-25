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

## 10. Ready for a first release

Settle what is hard to change once packages are public.

- [x] `LoomProjectLoader` works in a file-based app (source-generated JSON)
- [x] `$$(name)` for a literal `$(name)`, e.g. an MSBuild property passed to a tool
- [x] A variable's or parameter default's value can use `$(other)`, resolved when the run starts; loops and undefined names fail before anything runs. Values from `--set` and the environment are taken as they are.
- [x] Step conditions and allowed failures: `when:` and `continueOnError:` on a step, JSON `"when"` and `"continueOnError"`
- [x] `CHANGELOG.md`; the README describes the current version only

## 11. Common defaults

- [x] `dotnet-test`: `noRestore`, `framework`, loggers, results directory and coverage collection
- [x] `dotnet-format` (with a verify-only gate) and `dotnet-tool-restore`
- [x] `download-file`, with an optional SHA-256 check and no partial files
- [x] `docker-compose-up` (detached, waits for healthy services) and `docker-compose-down`; docker progress on stderr is logged as information
- [x] `--target` more than once, `--skip <target>`, `--no-deps`
- [x] `ExportToCi(...)` / JSON `exportToCi`: variables to later CI steps via `GITHUB_OUTPUT` or `task.setvariable`, secrets masked
- [x] The `dotnet` tasks set `DOTNET_NOLOGO=1` unless it is already set

## 12. A VS Code extension on the Visual Studio Marketplace

The Marketplace (marketplace.visualstudio.com) hosts extensions for VS Code, Visual Studio and
Azure DevOps, not .NET tools, so `LoomRunner.Cli` stays on nuget.org. What users install from the
Marketplace is a VS Code extension that edits Loom projects and runs targets through the `loom`
tool, offering to install it when it's missing. A Visual Studio extension or an Azure Pipelines
task could later be published under the same publisher; Pipelines already runs Loom as a plain
script step.

Check each step against the current docs when doing it: code.visualstudio.com/api/working-with-extensions/publishing-extension.

### What Loom needs first

- [x] `loom schema`: writes a JSON schema for `*.loom.json`, generated from the registered tasks
  and their inputs, so the schema can't drift from the code (`$schema` is already accepted).
  **Decided:** inputs come from the tasks' option properties; `[TaskInput(Name, Required)]` covers
  renamed and required ones. A test checks them against the names each task accepts.
- [x] `--list --json`: targets, descriptions, dependencies and parameters in a machine-readable
  form, for both `workflow.loom.cs` and `loom run x.loom.json`. **Decided:** `--json` on its own
  is an error; a secret parameter's default is left out; plugin-loading logs go to stderr.
- [x] Publish the schema on the website (`site/schema/loom.schema.json`; a test fails when it's
  out of date)
- [ ] Optional: submit it to SchemaStore so other editors pick it up too. Now possible: the
  site moved to https://loomrunner.com (2026-12-22), so the schema has a stable address,
  `https://loomrunner.com/schema/loom.schema.json`, for `*.loom.json`.

- [x] Release `v0.2.0` to nuget.org, so the extension can install `LoomRunner.Cli`. Published
  2026-12-22 from the `v0.2.0` tag. **Decided:** CI publishes with nuget.org trusted publishing
  (`NuGet/login`), not a stored API key. This worked for the first release too, when the
  package IDs didn't exist yet. Lesson from that release: `NUGET_USER` must be exactly the
  profile name. A trailing newline from pasting it gave "No matching trust policy" (HTTP 401).
- [ ] Request the `LoomRunner.` ID prefix reservation from nuget.org (README, "Releasing")

### The extension

- [x] `editors/vscode/`: a TypeScript extension bundled with esbuild, with `@vscode/test-cli` tests.
  CI runs them under xvfb against a `loom` built from the same commit (`LOOM_TEST_PATH`) and keeps
  the `.vsix` as an artifact. `scripts/copy-assets.mjs` copies the schema, icon and licence in, so
  there's one copy of each.
- [x] Validation and completion for `*.loom.json` (`contributes.jsonValidation`). **Decided:** the
  extension bundles the schema from `site/schema`, so it works offline; a `$schema` URL in the
  file still takes precedence.
- [x] A task provider: a VS Code task per target, from `--list --json` (the default target is in
  the Build group), and `"type": "loom"` tasks in `tasks.json`.
- [x] Failed steps in the Problems panel (extension 0.1.1). The failure lines (`fail: Step 'x'
  failed: ...`) name no file, so a plain problem matcher can't work. **Decided:** each task passes
  `--report <file>` (in the extension's workspace storage); when the task ends, the extension reads
  the report's `failures` and puts each one on the line of the workflow file that names the step
  (or its target, else the first line). The run stays an ordinary `ProcessExecution`, so the
  terminal and Ctrl+C behave as before, and it works with the released 0.2.0 tool. C# workflows
  also get `$msCompile` for their compile errors. Not chosen: `CustomExecution` (loses a real
  Ctrl+C on Windows) and file locations from Loom (needs source positions for every step).
- [x] Commands: "Loom: Run Target...", "Loom: Dry Run...", "Loom: Refresh Targets", and a
  Targets view in the Explorer with run and dry run buttons
- [x] Finds `loom` (the `loom.path` setting, then `PATH`, then `~/.dotnet/tools`), or offers
  `dotnet tool install -g LoomRunner.Cli`; uses `dotnet run workflow.loom.cs` for C# workflows,
  which needs only the SDK
- [x] `package.json` with everything the Marketplace listing needs: `publisher`, `name`,
  `displayName`, `description`, `version`, `engines.vscode`, `categories`, `keywords`,
  `repository`, `license`, and a PNG `icon` of at least 128x128 (SVG isn't accepted).
  **Decided:** `displayName` is "Loom Runner", matching the `LoomRunner.*` packages. "Loom" is a
  well-known product, and the Marketplace refuses a display name that's already in use (check
  when publishing). `name` is `loomrunner` (extension ID `putridparrot.loomrunner`): the
  Marketplace requires a name that's unique across all publishers, and the first publish was
  refused because `loom` is taken (`JRC-Knows.loom`). Commands keep the "Loom:" prefix.
- [x] The extension's own `README.md` (the listing page; images must be https URLs) and
  `CHANGELOG.md` (the listing's changelog tab).
- [x] Screenshots for the listing (extension 0.1.2), in `editors/vscode/media/`. **Decided:** they
  are real captures, regenerated with `npm run screenshots` (Windows): it opens VS Code with
  `screenshots/workspace`, sets up each scene with commands (`src/screenshots/drive.ts`), and
  captures the window (`screenshots/capture-window.ps1`; one click collapses the Explorer's folder
  section, which no command does). The README links them by absolute `raw.githubusercontent.com`
  URLs, because vsce rewrites relative links without the `editors/vscode/` folder. The demo
  workspace has its own `nuget.config` (nuget.org only): the repository's `local-packages` feed
  can hold an older local build of the same version.

### Publishing

1. [x] A publisher. **Decided:** the existing `putridparrot` publisher (it also publishes
   `putridparrot.piper-language`), so the extension ID is `putridparrot.loomrunner`.
2. [x] Credentials for `vsce`. **Decided:** Marketplace trusted publishing (`vsce publish --oidc`,
   vsce 4+), with a policy on the publisher for this repo, `ci.yml` and the `vscode-marketplace`
   environment. No stored token. Global Azure DevOps PATs are retired on 2027-01-27.
3. [x] Package it: CI packages the `.vsix` on every build and keeps it as an artifact.
4. [x] First publish: `vscode-v0.1.0`, a pre-release, published 2026-12-22 as
   `putridparrot.loomrunner`, with a GitHub release carrying the `.vsix`. The first attempt was
   refused because the name `loom` is taken; trusted publishing itself worked first time.
5. [x] Release from CI: a `vscode-v*` tag (separate from the packages' `v*` tags, so versions move
   independently) builds, tests, packages, and publishes, and attaches the `.vsix` to a GitHub
   release. The tag must match `package.json`. `git-info` now needs a digit after the `v`, so
   these tags don't set `git_version`.
6. [x] Pre-releases: an odd minor version is packaged with `--pre-release` (the flag travels in
   the `.vsix`) and its GitHub release is marked as a pre-release. Even minor versions are
   releases.
7. [ ] **TODO, on hold:** publish the same `.vsix` to Open VSX, for VSCodium, Cursor and other
   editors that don't use the Microsoft Marketplace. Stopped 2026-12-22 because of problems
   creating the open-vsx.org / Eclipse account. The CI step is in place but off: it runs only
   when the repository variable `OPENVSX_ENABLED` is `true`. To resume, sort out the account,
   then follow the setup below and set the variable. CI is ready: the release job runs
   `ovsx publish --packagePath loom.vsix --skip-duplicate`, with the `OVSX_PAT` environment
   secret when it's set, else `--trusted-publishing`. Open VSX reads the pre-release flag from
   the `.vsix`. **Decided:** trusted publishing, as for nuget.org and the Marketplace, but Open VSX
   only allows it once the extension has a version there and the namespace has an owner, so the
   first version needs a token. Waiting on: the open-vsx.org account, Publisher Agreement, token
   and namespace; the first publish; then the namespace claim and the trusted publisher (README,
   "Releasing the VS Code extension").
8. [ ] Optional: verify the publisher's domain (a DNS TXT record, from the publisher's settings)
   for the verified badge. The domain is loomrunner.com, in Cloudflare DNS.
9. [x] Link the extension from the README (intro and the JSON schema section) and the website
   ("Get started" and the footer).

## 13. Easier to discover and start with

Written 2026-12-22, once the packages and the extension were published.

- [x] Release `v0.2.1`: the package icon and the `git-info` release-tag fix.
- [x] Task descriptions: each task describes itself and its inputs, from the code. `loom tasks`
  shows them, `loom tasks <name>` shows one task's usage, and the JSON schema carries them as
  `description`, so editors (the extension included) show them in hover and completion. Plugin
  tasks can do the same. Builds on `[TaskInput]` (phase 12).
  **Decided:** the text lives in attributes (`[TaskDescription]`, `[TaskInput(Description)]`),
  not the XML doc comments, so it's there at runtime without shipping XML files, and is written
  for people writing JSON rather than C#. The task list goes in the schema's `enumDescriptions`,
  which VS Code shows beside each completion. A test requires a description for every built-in
  task and input. The extension picks them up when it's next released with a fresh schema.
- [x] A `dotnet new` template: `dotnet new loom` creates a working `workflow.loom.cs` that uses the
  published packages (`#:package`), with a target or two and a parameter.
  **Decided:** a `LoomRunner.Templates` package from `templates/Loom.Templates`, packed and
  published with the others. The workflow has `build`, `test` (default) and `pack` targets for
  `--solution` (default `.`, the one in the current directory) and a `configuration` parameter.
  The package version is a template parameter, `--loom-version`, defaulting to `<Version>` in
  `Directory.Build.props` (a test keeps them in step). Another test builds the generated
  workflow against this repo's source, so an API change can't break it unnoticed. Usable once
  the next version is released.
- [x] Validate the plan in `--dry-run`: report unknown tasks, missing required inputs and undefined
  variables, not only the step names. Values set at runtime need to be declared, or reported as
  "unknown until run".
  **Decided:** unknown tasks already fail when a project loads, and a C# workflow can't name one.
  The check walks the planned steps in run order (only what the plan runs: `--step`, and targets
  skipped by a condition or as up to date, are honoured) and reports missing required inputs,
  unknown inputs and an option set both ways, by the rules `TaskOptions` applies, plus `$(name)`
  references in display names, inputs and text options that nothing defines. Tasks declare what
  they set with `ISetsVariables` (`exec`, `git-info`); any other task sets nothing, and an inline
  step makes later unknowns "unknown until run", not errors. A problem makes the dry run exit 1.
- [x] Release `v0.3.0` (task descriptions, `LoomRunner.Templates`, the dry-run check) and the
  extension as `vscode-v0.1.3`, so its bundled schema has the descriptions.

## 14. Everyday polish

Written 2026-12-22, after the 0.3.0 release. Three small, independent changes; the secrets work
(optional secrets, safer ways to supply them) is still being thought through and isn't here.

- [x] More from `exec`: capture standard error into a variable (`captureStderrAs`), and keep the
  command's output out of the log without capturing it (`logOutput: false`), for a tool that
  prints something noisy or sensitive. A captured secret's output is already kept out of the log;
  the new inputs follow the same rule. `exec` declares the new variable with `ISetsVariables`.
- [x] Log to a file: `--log-file <path>` writes the full debug-level log to a file while the console
  stays at its usual level, with secrets masked in both.
  **Decided:** an existing file is overwritten, so a file holds one run. CI log commands stay on
  the console. Only a run writes it, not `--dry-run` or `--list`; a file that can't be created
  fails the run before any step.
- [x] `--graph`: print the targets and their dependencies as a Mermaid flowchart, for pasting into
  a README or a pull request. Mark the default target, and with `--target`, only what that target
  pulls in. Works for C# workflows and `loom run` projects alike.
  **Decided:** plain Mermaid without code fences, so it can be saved as a `.mmd` file or put in a
  fence. Arrows run from a dependency to what needs it. Nodes get generated ids and escaped labels,
  with the description after a `<br/>` (the one tag every renderer keeps). `--target` uses the same
  resolution as a run, so `--skip` and `--no-deps` apply. It can't be combined with `--list` or
  `--dry-run`.
- [x] Release `v0.4.0` (the three items above, and the debug log of each command) and the
  extension as `vscode-v0.1.4`, whose bundled schema has `exec`'s new inputs.

## 15. Testing tasks, and build secrets

Written 2026-12-22, after the 0.4.0 release. The wider secrets work (optional secrets, safer ways
to supply them) is still being thought through and isn't here.

- [x] A way to replace how processes are started. `ProcessRunner` is static, so a task that runs a
  program can only be tested by running it. Add a process-starting seam that tasks reach through
  their `StepContext` (or `WorkflowContext`), with today's behaviour as the default, so existing
  tasks and plugins keep working unchanged. Decide where it lives and how a test swaps it in.
  Move Loom's own task tests onto it where they only check the command line a task builds, so
  fewer of them start real `dotnet`, `git` or `cmd` processes.
  Decided: `IProcessRunner` (one method, taking a `ProcessRequest`) on `WorkflowContext.Processes`,
  defaulting to `SystemProcessRunner`; `RunCheckedAsync` and a new context-taking `RunAsync` go
  through it, and `Workflow.WithProcessRunner` sets it for a whole run. The static overloads with
  no context stay as they were. Tests that start `dotnet` or `docker` only to see a failure moved
  to a fake (`tests/Shared/FakeProcessRunner.cs`, the seed of `LoomRunner.Testing`). The git and
  `exec` tests still run the real programs: they check real behaviour against real repositories
  and commands, not only the command line.
- [x] A `LoomRunner.Testing` package for people writing tasks: a ready-made `StepContext` (inputs,
  list inputs, variables, secrets, working directory), a logger that records what was written, and
  a fake process runner that returns scripted output and exit codes and records each command it
  was asked to run. Packed and published with the others; the sample plugin gets a test using it.
  Decided: `TaskHarness` (builds the context and runs a task; expands `$(name)` and redacts
  secrets as a run does), `RecordingLogger` and `FakeProcessRunner`, with no dependency on a test
  framework. It reaches Core's internal redactor through `InternalsVisibleTo`, so use it at the
  same version as `LoomRunner.Core`. Loom's own tests use it in place of the shared test copy.
  `samples/plugin-tests` uses the package (0.5.0, so it restores once that's published); the
  repo's `Loom.Testing.Tests` compiles the same tests against the source, so they run in CI now.
- [x] `docker-build` build secrets: a `secrets` input passing each secret with `--secret`, so a
  token used during the build (a private NuGet feed, say) never lands in the image's history the
  way a `buildArgs` value does. Support `id=...,env=...` (from an environment variable) and
  `id=...,src=...` (from a file); a value from a workflow variable goes in through an environment
  variable, so it isn't on the command line. Needs BuildKit, which current Docker uses by default.
  Document the Dockerfile side (`RUN --mount=type=secret,id=...`) and warn against `buildArgs`
  for secrets.
  Decided: a workflow value is written `id=...,value=$(variable)` (Loom's own form; everything
  after `value=` is the value) and goes to docker as `env=LOOM_SECRET_<ID>`. Errors never quote
  a value. The warning is at run time too: a build argument containing a secret variable's value
  (four characters or more) logs one. Tested with `TaskHarness`, without Docker.
- [x] Release `v0.5.0` (the process runner seam, `LoomRunner.Testing`, `docker-build` secrets):
  bump `samples/plugin-tests` along with the other samples. With it, `vscode-v0.1.5` for the
  `secrets` input's completion.

## 16. Release pipeline tasks

Written 2026-12-23, after comparing Loom's tasks with Cake, FAKE and NAnt. **Decided:** built-in
tasks with no third-party dependencies ship in the core packages and the CLI, grouped by domain;
a separate contrib download waits for plugins from NuGet, a 1.0 Core API and outside maintainers.
A task earns its place when it reads structured data into variables, handles a secret, is awkward
to run portably from a shell, or is something `*.loom.json` users need.

- [x] `xml-peek` and `xml-poke` (#32). **Decided:** peek fails when the XPath matches more than one
  node; poke sets every match and keeps the file's layout, line endings, encoding and BOM; no DTDs.
- [x] `json-peek` and `json-poke` (#33). **Decided:** a dotted path with `[0]` and `['a.b']`; keys
  match ignoring case when there's no exact one, as `transform-config` does; poke replaces only
  the value's text, so comments survive, and doesn't add missing keys.
- [x] `release-notes` (#34): a version's section of a Keep a Changelog style file, failing when
  the version given has none.
- [x] `github-release` in a new `LoomRunner.Tasks.GitHub` package (#35). **Decided:** the REST API
  through `HttpClient`, no Octokit; everything is checked before anything is sent; an existing
  release is an error unless `allowExisting`.
- [x] `http-request` (#36): webhooks and API calls, never quoting a header's value.
- [x] `git-version` (#37): a SemVer version for any commit from the nearest release tag, as MinVer
  does. **Decided:** a separate task, leaving `git-info`'s `git_version` as the tag alone; a
  shallow clone is an error unless `allowShallow`.
- [x] The `pack` target versions builds with `git-version` (#38), so builds between releases are
  `0.6.1-alpha.N` rather than the last release's number; the CI `pack` job fetches full history.
- [x] Release `v0.6.0` (#39), with a GitHub release made by a new `release` target (`release-notes` and
  `github-release`, the first real run of `github-release`), run by CI after the nuget.org
  publish. Bump the samples, the template default and the `#:package` lines. With it,
  `vscode-v0.1.6` for the new tasks' completion.

## 17. Secrets off the command line, and Azure DevOps

Written 2026-12-23, for teams that build in Azure Pipelines, push to Azure Container Registry and
run builds as a service principal. **Decided:** the Azure tasks run the Azure CLI rather than the
Azure SDK, so Loom takes no new dependency, and they work with whatever `az` is signed in as:
`AzureCLI@2`'s service connection, `azure-login`, a managed identity, or you.

- [x] Read secrets from outside the command line (#40): `--variables <file>` (`.json` or `.env`)
  and .NET user secrets (`WithUserSecrets(id)`, `"userSecretsId"`). **Decided:** `--set` wins,
  then `--variables` files (the later one first), then user secrets, then a parameter's
  environment variable, then its default; every user-secrets value is redacted, a file's only
  when declared secret.
- [x] `ci-build-number` (#41): the pipeline run's build number from `git-version`. **Decided:** the
  number is checked against Azure Pipelines' rules everywhere, so a local run catches a bad one;
  under GitHub Actions it does nothing.
- [x] `LoomRunner.Tasks.Azure` with `azure-login` and `acr-login` (#42). **Decided:** a secret or
  federated token goes to `az` as `@file` in a temporary file only the user can read, never on a
  command line; the ACR token goes to `docker login` on standard input.
- [x] `azure-keyvault-secret`, and `WorkflowContext.SetSecret` for any task that fetches a secret
  (#43). The variable is made a secret whether or not the workflow declared it.
- [x] Release `v0.7.0` (#44), with `vscode-v0.1.7` for the new tasks' completion. The new
  `LoomRunner.Tasks.Azure` package published through trusted publishing with no extra set-up.
- [x] README recipe: `nuget-push` to an Azure Artifacts feed. **Decided:** it relies on
  `NuGetAuthenticate@1` and the credential provider rather than mapping `System.AccessToken`
  into a variable, so the token never passes through Loom.
- [ ] Run the Azure tasks once against a real service principal, registry and vault. They were
  released tested with fakes, and against the real `az` only for failures.

## 18. Reporting in CI

Written 2026-12-23. **Decided:** results go where each CI system shows them (Azure Pipelines' Tests
tab; GitHub Actions has none, so its job summary), and the log gets the counts everywhere.

- [x] `dotnet-test`'s `publishResults`: `.trx` results to the Tests tab (`##vso[results.publish]`)
  and a table per project on GitHub's job summary, failed tests or not. **Decided:** opt-in, so a
  pipeline that already has a `PublishTestResults` step doesn't publish twice; by default each
  project writes to a folder of its own, since a project's results are the `.trx` files that are
  new in its folder and concurrent steps would otherwise mix them. This repo's `test` target uses it.
- [x] `dotnet-test`'s `publishCoverage`: Coverlet's collector unless one is given, every project's
  Cobertura merged line by line into one report (`##vso[codecoverage.publish]`, and a table per
  assembly on GitHub's job summary), and `minimumCoverage` as a gate. **Decided:** merged per step,
  since summing files double-counts code that several test projects run; Azure shows one report per
  job, so a second one published logs a warning. This repo's `test` target doesn't use it: its one
  step per project would give eight partial tables.
- [x] The run summary in Azure Pipelines too: `AppendCiSummary` collects the run's markdown in one
  `Loom.md` in `$(Agent.TempDirectory)`, uploaded when the run finishes
  (`##vso[task.uploadsummary]`) to the run's Extensions tab, so the results and coverage tables
  show there as well. Summary markdown is now redacted like the log. **Decided:** one file uploaded
  at the end, not one per call, since each uploaded file is a section of its own.
- [x] The run's own table on the summary page: targets, results, times, failed steps. **Decided:**
  on by default (`--no-ci-summary`, `.CiSummary(false)`, `"ciSummary": false` to leave it out),
  written last, under what the steps added; Azure's summary needs `AGENT_TEMPDIRECTORY`, so a
  local `--ci azure` run leaves no files behind.
- [x] `ci-build-tag`: tags the Azure Pipelines run (`##vso[build.addbuildtag]`); elsewhere it
  says why it did nothing, as `ci-build-number` does.
- [x] Release `v0.8.0` (#50), with `vscode-v0.1.8` for the new inputs' completion. The Azure DevOps
  sample moves to 0.8.0 with it: `PublishResults`, `PublishCoverage` and `ci-build-tag` replace
  its `PublishTestResults@2` step. Before tagging: run the release target dry, and check the
  sample against packages packed locally.

## 19. Settings per environment

Written 2026-12-23. **Decided:** a run's environment picks a variables file by name,
`loom.<environment>.json` or `.env` in the working directory, rather than a list of files
configured in the workflow: no set-up, and the same name in every repository.

- [x] Read `loom.<environment>.json` or `loom.<environment>.env` for the run's environment:
  `--environment`, `--set` or `--variables`, else the workflow's own `environment` variable, else a
  parameter named `environment` (its environment variable or default). **Decided:** it sits
  under `--set` and `--variables` and over user secrets; both files for one environment is an
  error; only a plain name picks a file, so `eu/west` or a `$(...)` template loads nothing. The
  log and `--dry-run` name the file.

## 20. Targets that mustn't overlap

Written 2026-12-23. **Decided:** a target names the resources it needs to itself
(`.Exclusive("database")`, `"exclusive"` in JSON) rather than naming the targets it can't run
with, so a new target only has to say what it uses.

- [x] One lock per resource named by a target in the run. A target takes its locks once its
  dependencies have finished, sorted by name so two targets can never each hold one the other
  is waiting for, and holds them until its finally steps have run. Waiting is logged with the
  holder, holds no `--max-parallel` slot and isn't counted in the target's time; in fail-fast
  mode a failure cancels the wait. `--list`, `--list --json` and `--dry-run` show the resources.

## 21. Several config overlays

Written 2026-12-23. **Decided:** arrays are still replaced as a whole, and `"A:B"` keys are only
paths when asked (`keyPaths`), since keys such as URLs can hold a colon. The C# property is now
`Overlays` (a list), like `docker-build`'s `Tags`: a breaking change for C# workflows only, as a
JSON string is still a one-item list.

- [x] `transform-config`: `overlay` takes several files, merged in order; `optionalOverlays` skips
  one that isn't there; `keyPaths` reads `"A:B"` overlay keys as paths, making missing objects and
  rejecting a path through a value or an array.
- [x] At the 0.9.0 release: `samples/consumer`, the README's copy of it and the site use
  `Overlays`, once they reference 0.9.0.

## 22. Build images in Azure Container Registry, and clean up old tags

Written 2026-12-23. **Decided:** `acr-build` takes the same inputs as `docker-build` where `az acr
build` has them, so moving a build into ACR is a change of task name and a `Registry`. A tag may
keep the registry's login server, which is dropped, since ACR names images within the registry;
another registry's login server is an error. ACR's build log is streamed, unlike `az`'s other
output, which can hold a token.

- [x] `acr-build`: `registry`, `tag`, `dockerfile`, `context`, `target`, `platform`, `buildArgs`,
  `secretBuildArgs`, `noCache`, `noPush`, `environmentVariables`. A secret in a plain build
  argument is warned about, pointing to `secretBuildArgs`.
- [x] `acr-clean-tags`: `registry`, `repository`, `keep`, `olderThanDays`, `keepTags`,
  `deleteImages`, `dryRun`, `environmentVariables`. **Decided:** it runs from the agent with
  `az acr repository` rather than as an `acr purge` ACR task, so it needs only `AcrPull` and `AcrDelete`, and
  `dryRun` can show exactly what it will do. One of `keep` and `olderThanDays` is required. It
  untags by default; `deleteImages` deletes an image only when none of its tags is kept.
- [x] At the 0.9.0 release: `acr-build` and `acr-clean-tags` chips on the site, and a mention in
  `samples/azure-devops` as the way to build without Docker on the agent.
- [x] Release `v0.9.0`, with `vscode-v0.1.9` for the new inputs' completion: settings per
  environment (phase 19), exclusive targets (phase 20), config overlays (phase 21) and the ACR
  tasks (this phase).

## 23. Targets that ask first

Written 2026-12-23. **Decided:** Loom asks about every such target in the run before anything
starts, rather than as each is reached, so a "no" leaves nothing half done and a long run never
stops partway for an answer. Whether anyone can answer comes from the real environment (a CI
system detected, or input redirected), not `--ci`, which only picks the output format. A "no" is
exit code 130, like Ctrl+C; nobody to answer is 1.

- [x] `.RequireConfirmation(message)` and `"confirm"` (`true` or the question), `--yes`/`-y`, the
  question expanded and redacted, `[asks first]` in `--list`, `"confirm"` in `--list --json`, and
  the targets that ask in `--dry-run`.

## 24. One block per target

Written 2026-12-23. **Decided:** opt-in (`--group-output`), since live output is better for a long
target; and only in effect when two targets could run at once, so a sequential run still streams
and keeps a CI log group per step. Lines are held per target, formatted as logged and redacted
when printed; a block prints under one lock, so no other line lands inside it. In CI a block of
more than one line is a log group named after the target.

- [x] `--group-output` / `--no-group-output`, `.GroupOutput()` and `"groupOutput"`; a step's
  failure is the last line of its target's block.

## 25. Matrix targets

Written 2026-12-23. **Decided:** a matrix makes ordinary targets, named after the matrix and its
values in axis order (`test-net8.0-linux`), plus one named after the matrix that depends on them
all. So `--target`, `--list`, `--graph`, `dependsOn`, the run summary and `--group-output` need
nothing new. A combination's values are put in when its target is built, not looked up at run
time: variables are shared by the whole run, so targets running at once can't each have their
own. In JSON that is `$(matrix.axis)`, filled in across the whole target when the project loads,
and an error in a target without a matrix. Values go into target names, so they can't hold spaces.

- [x] `.Matrix(name, axes, configure)` with `MatrixBuilder.Axis(...)`/`.Exclude(...)` and
  `MatrixCell`; JSON `"matrix"` with `"exclude"` and `$(matrix.axis)`.

## 26. Sharing targets between JSON projects

Written 2026-12-23. **Decided:** includes are merged when the project loads, so everything after
the loader sees one project. An included file holds only `include`, `variables`, `secrets`,
`parameters` and `targets`; settings for the whole run stay in the main file. The including file's
variables and parameters win, so it can change a shared default; a target defined twice is an
error rather than an override, so a project can't quietly replace a shared target. Paths in steps
stay relative to the working directory, not the included file. C# needs nothing new: an extension
method in a shared library, documented in the README.

- [x] `"include"`, nested includes relative to the including file, a file reached twice taken in
  once, and errors for cycles, missing files, run settings in an included file and targets
  defined twice. The VS Code extension refreshes every JSON project's targets when any changes.
- [x] Release `v0.10.0`, with `vscode-v0.1.10` for the new properties' completion and the refresh:
  confirmation (phase 23), grouped output (phase 24), matrix targets (phase 25) and includes (this
  phase).

## Monorepos and git hooks: design (phases 27 to 30)

Written 2026-12-23. Phase 27 was decided and built on 2026-12-24. Phases 28 to 30 are still
proposed, with their open questions marked **To decide**.

**The problem.** Git has one set of hooks per repository, but a monorepo holds many projects.
Husky ties installing hooks to one `package.json` and npm's `prepare` step, so an app in
`apps/web/` needs workarounds (`"prepare": "cd ../.. && husky apps/web/.husky"`), and the other
projects share its hooks or go without. Husky.Net makes the same root-folder assumption, through
MSBuild instead of npm. Hooks also drift from CI: the pre-commit check and the pipeline are
written twice, and stop agreeing.

**The idea.** Install one dispatcher at the repository root. When a hook fires, it works out
which projects the staged files belong to, and runs only their checks. The checks are ordinary
Loom targets, the same ones CI runs. That needs Loom to know which targets a change affects,
which is useful on its own: in CI, a pull request that touches one service shouldn't test all
twelve. So the order is:

1. Phase 27, affected targets: the engine.
2. Phase 28, `loom hooks`: a thin layer on top of it.
3. Phase 29, commit messages and per-project versions: builds on both.
4. Phase 30, `loom doctor`: independent, small.

Phase 31, AI tasks, came later and isn't part of this design.

**Others in this space:**
- lefthook (Go) handles monorepos reasonably well: a `root` per command, and staged files filtered
  by glob.
- pre-commit (Python) has a large library of ready-made hooks.
- Nx and Turborepo do "affected" for JavaScript monorepos.

A plain "better Husky" would be a crowded field. What Loom adds is one definition for hooks, local
runs and CI, aware of .NET projects, with the engine's parallelism, incremental skipping, secret
redaction and summaries.

**Not in these phases:** a shared build cache, like Turborepo's remote cache: incremental outputs
from CI reused on a laptop, stored in Azure Blob Storage. It's large and pays off only in big
repos; it stays in the backlog.

## 27. Affected targets

**Done**, in three pull requests:

1. The core: `paths`, `--affected-files`, `--affected-since`, choosing the targets, and "not
   affected" in the output.
2. .NET projects and includes: `project`, the folder default for included files, and
   `affectsEverything`.
3. CI: a bare `--affected`, `--list --affected --json`, and the pipeline documentation.

Run only the targets a change affects: `--affected-since origin/main` in CI, and the staged files
in a hook.

**Which files a target is about.** A target says which files it depends on, by any of these:
- `"paths": ["apps/web/**", "libs/ui/**"]` (`.Paths(...)` in C#): explicit globs, for any
  language. The same glob rules as `incremental`, including `!` excludes.
- `incremental`'s `inputs`, when it has no `paths`: they already say which files matter.
- `"project": "src/Api/Api.csproj"` (`.Project(...)`): the project's folder, plus the folders of
  every project it references (`ProjectReference`s, followed transitively).
- **Decided:** a target in an included file, with none of the above, defaults to that file's
  folder. A project's own `*.loom.json` in its folder then needs no `paths`. Only for included
  files in a subfolder of the working directory, and `--dry-run` says so. A shared file such as
  `../shared/dotnet.loom.json` gets no default: its targets work on the including project's files,
  so its own folder would leave them out when they matter.

With none of these, Loom can't tell, so the target runs if it was asked for (see "What runs").

**What changed.**
- `--affected-since <ref>` takes the files changed between the merge base of `<ref>` and `HEAD`.
  Renames count both paths, and deletions count.
- **Decided:** uncommitted changes and untracked files count locally but not in CI;
  `--uncommitted` and `--no-uncommitted` override it.
- `--affected-files <file>` takes a list of files from a file or stdin, which hooks and other tools
  can use.
- In CI, a bare `--affected` reads the pull request's target branch: `System.PullRequest.TargetBranch`
  in Azure Pipelines, `GITHUB_BASE_REF` in GitHub Actions. Outside a pull request it is an error
  that says to give a ref.
- A shallow clone without the merge base is a clear error naming `fetch-depth: 0`, as `git-version`
  does.
- `"affectsEverything": ["global.json", "Directory.Build.props", "Directory.Packages.props"]`:
  changing one of these makes every target affected. The workflow file and its includes are
  always on the list, wherever they are.

**What runs.** Of the requested targets and their dependencies:
- **Affected:** a changed file matches the target, or it depends on an affected target. If only a
  library changed, the tests of everything built on it run too, as in Nx; otherwise a change to it
  could break them unseen. `--skip` and `--no-deps` don't change what counts as affected.
- **Needed:** every dependency of something that runs, affected or not, since it needs their
  outputs (incremental targets can still skip themselves).
- **Can't tell:** a target with steps but no paths runs if it was requested, directly or through a
  group. It doesn't make what depends on it affected: otherwise one `restore` without paths would
  make everything run every time. When only targets with paths need it, it runs when they do.
- **Groups:** a target with neither steps nor paths, such as `all` or a matrix's own target, only
  passes the request on to each of its dependencies. It doesn't pull in the unaffected ones.

A target left out shows as "not affected" in the summary and the run report, and isn't a failure.
`--dry-run` says why each target runs or doesn't ("no changed file matches apps/web/**").
`--list --affected --json` prints the affected targets, so a pipeline can fan out jobs from them.

**Matrices:** the paths apply to every combination; a `$(matrix.axis)` in `paths` gives each
combination its own.

- [x] `paths` / `.Paths(...)`, with `incremental`'s inputs as the default.
- [x] `--affected-since` and `--affected-files`.
- [x] "Not affected" in the summary, the report and `--dry-run`.
- [x] `project` / `.Project(...)` with `ProjectReference`s followed, and the default for included
  files.
- [x] `affectsEverything`, with the workflow file and its includes always on it.
- [x] `--affected` in CI, and `--list --affected --json`, which lists what the same command would run
  without `--list`, and marks what only runs because another target needs it.
- [x] A README section for a monorepo pipeline, and an Azure Pipelines example that fans out over
  `--list --affected --json`.
- **Decided:** read `ProjectReference`s by parsing the XML, not by MSBuild evaluation, which is
  right more often but slower and a heavy dependency. `paths` is the way out for references set by
  conditions or imports, which parsing misses.
- [x] Release `v0.11.0`, with `vscode-v0.1.11` for the new properties' completion.

## 28. `loom hooks`

**Proposed.** Git hooks that run Loom targets, in any folder layout. Part of the existing CLI, so
one `dotnet tool restore` gets everything. It also works in a repository with no Loom workflow,
where hook targets just run commands, so it can stand alone as the "better Husky".

**Configuration.** Hooks belong to the main project. A project's own targets can live in its own
folder's file, brought in with `include`:

```json
{
  "include": ["apps/web/web.loom.json", "src/Api/api.loom.json"],
  "hooks": {
    "pre-commit": { "targets": ["format", "lint"], "restage": true },
    "commit-msg": { "targets": ["commit-message"] },
    "pre-push": { "targets": ["test"] }
  }
}
```

In C#, it's `.Hook("pre-commit", "format", "lint")`. A hook runs its targets with
`--affected-files` (phase 27) set to the files the hook is about, so a change under `apps/web/` runs
`apps/web`'s `format` and `lint` and nothing else. Which files those are depends on the hook:
- `pre-commit` and `commit-msg`: the staged files.
- `pre-push`: the files changed by the commits being pushed, since nothing need be staged by then.
  Git gives the hook each ref's local and remote commits on standard input. For a new branch,
  whose remote commit is all zeros, compare with where it split from the remote's default branch,
  or if there's none, such as for the first push to an empty repository, take every file.
  Deleting a remote branch runs nothing.
- `post-merge`: `ORIG_HEAD..HEAD`.
- Any other hook: no list, so its targets all run.

The hook's name is any hook git runs on a developer's machine, and anything else is an error, since a
misspelt one would never run. `pre-commit`, `commit-msg`, `pre-push` and `post-merge` are the ones
expected to matter.

**Installing.**
- `loom hooks install` writes a short `sh` script per configured hook into `.loom/hooks/`
  (gitignored) and sets `core.hooksPath` to it. Git for Windows runs `sh` hooks, so one script
  works everywhere.
- The script runs `loom hooks run <hook> "$@"` through the same `loom` the install used: the local
  tool manifest (`dotnet loom`) when there is one, otherwise the global tool.
- If `core.hooksPath` already points somewhere else, from another tool, install refuses and says
  so, unless given `--force`.
- **Decided:** hooks already in `.git/hooks` run first, and install says so. Git ignores that folder
  once `core.hooksPath` is set, so those Loom doesn't configure, such as Git LFS's, get a script that
  passes on to them.
- A linked worktree needs its own install, since `.loom/hooks` isn't in git.
- `loom hooks uninstall` puts `core.hooksPath` back. `loom hooks list` shows what's installed and
  what each hook runs.
- **Several workflows in one repository**, the case Husky handles worst: `install` takes several
  workflow files, and adds to those already installed (`loom.hooksWorkflow` in git's config). The
  hook's script runs each one. A target that says which files it's about goes by those. One that
  doesn't ignores files in the other workflows' folders, unless its own workflow's folder contains
  them. Files in no workflow's folder count for all, so a workflow in `build/` still sees `src/`.
- **Installing for everyone.** **Decided:** running a workflow warns when it has hooks and they
  aren't installed, except in CI, or when another tool has set `core.hooksPath`. That's in the
  workflow, so `dotnet run workflow.loom.cs` does it too. An opt-in MSBuild package that installs on restore, as Husky.Net
  does, only if people ask.

**Running.**
- `loom hooks run pre-commit` reads the staged files (`git diff --cached --name-only`) and runs the
  hook's targets for them. Deleted files count towards what's affected, but aren't in
  `$(hook.files)`, since a formatter can't open them.
- A target's steps see the hook's files as `$(hook.files)`, a list input filtered to that target's
  paths. As with `$(matrix.axis)`, it's filled in per target, since variables are shared by the
  run. It's relative to the folder the step runs in, since `dotnet format` silently ignores absolute
  paths, and a step with no files is skipped. Example: `dotnet format --include $(hook.files)`. `commit-msg` gets the message file as
  `$(hook.message_file)`.
- **`restage`:** after the targets succeed, staged files they changed are added again, so a
  formatter's fixes go into the commit.
- **Partly staged files** (some changes staged, some not) are the hard case: re-adding one would
  commit the unstaged changes too. **Decided for the first version:** never re-add one. If a target
  changed it, the hook fails and says to stage or stash the rest. lint-staged instead stashes the
  unstaged changes before running and restores them after; that's more convenient, but it's where
  lint-staged's worst bugs have been. Revisit only if people ask.
- Git sets `GIT_DIR`, `GIT_INDEX_FILE` and the like for a hook. Targets don't get them, or a test that
  makes its own repository would act on this one. For `git commit -a`, whose index is a temporary
  one, Loom still reads the right list.
- **Ways out:**
  - `git commit --no-verify` still works;
  - `LOOM_HOOKS=0` turns every hook off;
  - hooks never run in CI (detected as now);
  - during a rebase, `pre-commit` runs as git runs it.
- **Output:** short when everything passes (one line per target); on a failure, that target's
  output as one block (`--group-output`), and the exit code git expects.
- **Speed.** A hook runs on every commit:
  - the packaged `loom` tool starts in a fraction of a second;
  - a `*.loom.cs` workflow that uses `#:package` starts in 0.12 s on .NET 11 and 0.27 s on .NET 10,
    since `dotnet run` reuses its build. A whole commit took 0.42 s with a hook and 0.10 s without.
    **Decided:** Loom doesn't need a cached start of its own. Only `#:project` references are slow
    (1.4 s), as in this repository, and there a cache could run stale code;
  - affected-only running and incremental targets keep the work itself small.

- [x] `loom run workflow.loom.cs`, and `loom <file>` for short: hooks have to start both kinds of
  workflow, so the CLI does too. The docs show `dotnet run` as well, since it needs only the SDK.
- [x] On the website, show `loom run workflow.loom.cs` beside `dotnet run`, in the 0.12.0 release PR,
  since the site goes live from `main`. Keep `dotnet run` for its CI sample.
- [x] `hooks` in JSON and `.Hook(...)` in C#; `loom hooks install | uninstall | list | run`; refusing a
  foreign `core.hooksPath`; `LOOM_HOOKS=0`.
- [x] Short output, `$(hook.files)` per target, `$(hook.message_file)`, `restage`, and the partly-staged rule.
- [x] Several workflows in one repository; a warning when hooks aren't installed.
- [x] A README section, including moving from Husky, Husky.Net and lefthook, and a monorepo
  sample: a .NET API and a JavaScript front end with their own hook targets.
- [x] The VS Code extension shows hooks beside targets, and runs one on the staged files.
- [x] Release `v0.12.0`, with `vscode-v0.1.12` for the hooks in its view.

## 29. Commit messages and per-project versions

**Done.** Builds on 27 and 28, and on `git-version` and `release-notes`.

- A `commit-message` task for the `commit-msg` hook. It checks conventional commits
  (`type(scope)!: subject`):
  - which types are allowed;
  - optionally, that the scope names a project;
  - the subject's length.
- **Versions from commit messages.** `git-version`'s `increment` gains `conventional`: since the last
  release tag, a breaking change bumps major, `feat` minor, and anything else patch.
- **Per-project versions in a monorepo.** `git-version` already takes a tag prefix, so
  `api/v1.4.0` works today. With phase 27 it can count only the commits that touch the project's
  paths, so a commit to the front end doesn't bump the API.
- **Writing the changelog.** A `changelog-update` task adds the commits since the last release to
  `## Unreleased`, grouped by type, without touching what's been edited by hand. Per project with
  a path to its own changelog.
- **Decided:** the version and changelog stay separate tasks, rather than one as in release-please.

In three PRs:

- [x] `commit-message`. Outside a hook it checks the commits since a branch (`since`), so the same
  target catches `git commit --no-verify` in CI.
- [x] `git-version`: `increment: conventional`, and counting only a project's commits (`paths`,
  `project`). Before 1.0.0 a breaking change bumps minor, so 1.0.0 is a person's decision.
- [x] `changelog-update`. A comment in the changelog says which commit it was updated at, so entries
  edited or deleted by hand aren't added again. Commits that change the changelog are left out.
- [x] Add the new tasks to the website's list in the release PR, since the site goes live from `main`.
- [x] Release `v0.13.0`, with `vscode-v0.1.13` for completion of the new tasks.

## 30. `loom doctor`

**Done.** Independent of 27 to 29, and small: checks that a machine can run the workflow.

It checks:
- the .NET SDK against `global.json`;
- that the tools the workflow's tasks run are on the `PATH`: `git`, `docker`, `az`, `helm` and so
  on;
- the parameters that have no value from any source;
- whether hooks are configured and installed;
- whether the Loom packages a C# workflow references match the CLI's version.

Output: a list with `ok`, or a reason and the fix ("az not found: install the Azure CLI,
https://..."), and exit code 1 if anything fails.

- [x] A task can say which programs it runs (`IRunsPrograms`, an optional interface like
  `ISetsVariables`; built-in tasks implement it), so `doctor` and `--dry-run` can check them. In a
  dry run it's only a note, since the plan may be for another machine.
- [x] `loom doctor` and `--doctor` for a C# workflow, with `--json` for tools.
- [x] Only what the default target needs, or the targets named, is a failure. What other targets need is
  a warning; otherwise every laptop would fail for want of the deploy target's secrets.
- [x] **Decided:** a workflow can't pin tool versions (`"tools": { "node": ">=20" }`), as mise and
  Volta do, at first; `dotnet tool restore` and `global.json` cover .NET. Add it if it's asked for.
- [x] Add it to the website in the release PR, and release `v0.14.0`. No extension release: its schema is
  the same.

## 31. AI tasks

**Proposed.** Use a model, or an agent and its skills, as a step, without tying a workflow to one
vendor: the same workflow can use Claude in CI and a local model on a laptop, by changing variables.
`exec` can already run an agent: `claude -p "/review-changes" --permission-mode dontAsk --allowedTools
"Read,Grep"`. Tasks add what makes that safe, portable and useful in a build. They go in a package of
their own, `LoomRunner.Tasks.AI`, so other builds don't get them.

**Two tasks, since they're different jobs:**

- **`ai-prompt`: one question, one answer.** Text in, such as a diff, a log or changelog entries, and
  text or JSON out. The model gets no tools, so it can't change anything. It uses the OpenAI-style chat
  API, which Ollama, LM Studio, llama.cpp and vLLM serve locally and many vendors serve too:
  `url`, `model`, and `apiKey` where there is one.
- **`agent`: works through a job itself,** reading files and running tools, by starting an agent's own
  command line. Loom's names for the settings (prompt, skill, tools, limits) are the same for each
  agent, and a small adapter turns them into its options. A setting an agent doesn't have is an
  error, not ignored: a limit that silently does nothing isn't one. Claude Code first. It works with a
  local model too, since Ollama serves the API it uses (`ANTHROPIC_BASE_URL`), given a model with a
  context of 64k or more.

**For both:**

- **Safe by default:** read-only tools unless the workflow lists more, and always a limit: on tokens for
  `ai-prompt`; on turns, and spending where there is any, for `agent`.
- **An answer the build can use:** given a JSON schema, the answer's properties become variables for
  later steps and conditions. Loom checks the answer against the schema itself, since servers differ
  in whether they enforce it and local models miss more often, and asks again a set number of times.
- **Clear failures:** no server, a failed sign-in, a limit reached, or an answer that doesn't fit fails
  the step. The model, tokens and any cost go in the log and the run summary.
- **Skills** are a folder with a `SKILL.md`. An agent that knows skills gets the name; `ai-prompt` can
  take the file as its instructions, but not the scripts that a skill may have.
- Uses to document: a draft of the release notes from `changelog-update`'s entries; explaining a
  failure in a finally step; reviewing a pull request for what tests can't check.
- **Rules for the docs:** its opinion is a draft or a warning, and tests decide whether a build
  passes. A pull request's text can contain instructions for the agent, so a build of one from
  outside gives it no secrets and nothing it can write to. A local model needs a build agent of your
  own with the memory for it: hosted ones are slow at it.
- **To decide:**
  - whether `ai-prompt` is built on `Microsoft.Extensions.AI`, so a C# workflow can pass any of its
    clients, or on `HttpClient` alone. Lean: `HttpClient`, as `http-request` does; it's one call;
  - which user settings `agent` loads: Claude Code's `--bare` gives the same result on every machine,
    but doesn't look for skills;
  - which agent comes second. The adapter isn't proven neutral until there are two.

- [ ] `ai-prompt`, tried with a local model and with a hosted one.
- [ ] `agent`, with Claude Code, limits and a schema, then a second agent.
- [ ] A release notes example, on the website too.

## 32. Where variables come from, and name collisions

**In progress.** Independent of 31. `$(build_version)` in a workflow doesn't say that `GitVersionTask`
sets it, and two steps that set the same name overwrite each other without a word.

**Showing where a value comes from:**

- [x] `--dry-run` lists the variables each step sets, from `ISetsVariables`. An inline C# step can't be
  listed, since it doesn't say what it sets.
- [x] Ship the XML docs in the packages (`GenerateDocumentationFile`), so hovering over a task in a C#
  workflow says which variables it sets. The docs were written, but no package included them.
- [x] `--dry-run --json`, for the hover below and other tools. A missing parameter is one of its problems and a
  skipped target keeps its steps, so an editor can ask about every target at once.
- [x] Release `v0.15.0`, which the hover needs.
- [x] The VS Code extension (0.1.14): hovering over `$(name)` says which step sets it, or which parameter it is.
  It reads `--dry-run --json` for every target, so the steps need Loom 0.15.0.

**Collisions, before this.** A run has one set of variables, ignoring case, and the last write wins:

- **The same task twice.** Two `GitVersionTask` steps, one each for the API and the front end, both
  set `build_version`. One after the other, each used before the next, that works. If their targets
  run at the same time, either can get the other's version, depending on timing. If a later target
  uses both, it sees only the last.
- **A name of your own.** A task replaces a variable or parameter that happens to be called
  `build_version`.
- **`--set` isn't always kept.** `git-version`, `git-info`, `changelog-update` and `release-notes` leave
  a `--set` value alone; `exec`, `http-request`, `json-peek`, `xml-peek`, `github-release` and
  `azure-keyvault-secret` replace it.

`variablePrefix` already avoids the first: `api_` on one step and `web_` on the other give
`$(api_version)` and `$(web_version)`. What's missing is being told that it's needed.

**Options for handling them:**

1. **Report it.** `--dry-run` names both steps and suggests `variablePrefix`. No workflow changes, but
   only a dry run says so, unless a real run checks too.
2. **Fail the run** when two steps that can run at the same time set the same name, since the result is
   then down to timing. Could break a workflow that works by luck.
3. **Name a step's outputs:** give the step an id and write `$(api.build_version)`. The plain name
   still works. This also says where a value comes from, but it's new syntax to learn, in C#, JSON
   and the schema.
4. **Keep variables to their target,** and pass them on through `dependsOn`. The safest, but it changes
   what every existing workflow means.

**Lean:** 1 first, then 2 if the reports prove accurate. 3 only if prefixes aren't enough, and not 4.

**Decided:**

- A collision is two steps with no order between them that set the same name, or a step that replaces a
  declared variable or parameter. A name set again in a fixed order is only listed.
- Only `--dry-run` reports them, until the reports have proved accurate.
- `--set` always wins, as do the variables files and user secrets, which are treated the same.

- [x] Settle those, and write the rules in the README.
- [x] Report collisions in `--dry-run` (`VariableCollisions`), going by dependencies rather than waves, since
  targets in different waves can overlap.
- [x] `--set` wins in every built-in task, through `WorkflowContext.SetVariable`.
- [x] Tests: the same task twice in sequence, in parallel targets, with different prefixes, and with
  a name that's also a parameter.
- [x] An example in the README of two versions in one workflow, using `variablePrefix`.
- [ ] Later: whether a real run should warn, or fail (option 2).

**Two tasks with the same name,** such as a plugin's task that's also called `git-version`:

- **JSON workflows, before this:** Loom refused to start, ignoring case, so it never ran the wrong one. But:
  - the error gave only the name, not the two classes or the plugin's file;
  - it stopped every workflow that loaded the plugin, even one that used neither task;
  - a new built-in task in a Loom release could break a plugin that already had the name, and the only
    fix was to rename the plugin's task and every use of it.
- **C# workflows:** a step uses the class, so the right task always runs. Two classes with the same
  name are a compiler error until one is written with its namespace. Two with the same `Name` run, but
  `--step git-version` selects both.

**Decided:** keep refusing, but only for a workflow that uses the name, with a warning for the rest. Never let a plugin replace a built-in task silently, and recommend a prefix of
your own (`acme-git-version`), which a later built-in won't take.

- [x] The error names both classes and the plugin's file, and says to rename one.
- [x] A test for it: a plugin against a built-in, two plugins, and names that differ only in case.
- [x] Recommend the prefix in the README's plugin section, and use one in the sample plugin.
- [x] A clash fails only a workflow that uses the name (`TaskRegistry`), so that upgrading Loom doesn't break the others.

## Suggested first session

Commit the fixes, do phase 1, then settle the two phase 2 decisions and prototype the API on `dotnet-build` before migrating the rest.
