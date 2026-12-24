namespace Loom.Cli.Tests;

/// <summary><c>loom hooks</c> in real repositories, with git running the scripts it installs.</summary>
[Collection(RepositoryPaths.BuildsLoomFromSource)]
public sealed class HooksCommandTests : HookRepository
{
    // "web" and "api" are each about a folder; each target notes its name, and what git set for the hook, if it can see it.
    private const string Workflow = """
        {
          "name": "hooks",
          "hooks": {
            "pre-commit": { "targets": ["web", "api"] },
            "pre-push": { "targets": ["web", "api"] }
          },
          "targets": {
            "web": { "paths": ["web/**"], "steps": [{ "task": "exec", "inputs": { "command": "sh", "arguments": ["-c", "echo web$GIT_DIR$GIT_INDEX_FILE >> \"$HOOK_LOG\"; test ! -f web/broken"] } }] },
            "api": { "paths": ["api/**"], "steps": [{ "task": "exec", "inputs": { "command": "sh", "arguments": ["-c", "echo api$GIT_DIR$GIT_INDEX_FILE >> \"$HOOK_LOG\""] } }] }
          }
        }
        """;

    [Fact]
    public void PreCommit_RunsWhatTheStagedFilesAffect_WithoutGitsVariables()
    {
        Install();
        Write(_repository, "api/unstaged.cs", "x");

        Commit("web/a.js");

        Assert.Equal(["web"], Ran());
    }

    [Fact]
    public void PreCommit_StopsTheCommit_WhenATargetFails()
    {
        Install();
        Write(_repository, "web/broken", "x");
        Git("add", ".");

        var (exitCode, output) = Run("git", _repository, "commit", "-q", "-m", "broken");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("web", output);
        Assert.Equal("workflow", Git("log", "-1", "--format=%s"));

        Git("commit", "-q", "--no-verify", "-m", "anyway");
    }

    [Fact]
    public void PreCommit_SeesTheFilesOfCommitAll_WhichAreNotInTheRepositorysIndex()
    {
        Install();
        Commit("web/a.js", "api/a.cs");
        Ran();
        Write(_repository, "api/a.cs", "changed");

        Git("commit", "-q", "-a", "-m", "all");

        Assert.Equal(["api"], Ran());
    }

    [Fact]
    public void AWorkflowInASubfolder_RunsThere_ForThatFoldersFiles()
    {
        Write(_repository, "it's a café/build.loom.json", Workflow);
        Loom(Path.Combine(_repository, "it's a café"), "hooks", "install");

        // Not the workflow file itself, which affects everything.
        Commit("web/outside.js", "it's a café/api/a.cs");

        Assert.Equal(["api"], Ran());
    }

    [Fact]
    public void PrePush_RunsWhatThePushedCommitsAffect()
    {
        Git("init", "-q", "--bare", "../remote.git");
        Git("remote", "add", "origin", "../remote.git");
        Write(_repository, "build.loom.json", Workflow);
        Commit("readme.md", "build.loom.json");
        Git("push", "-q", "origin", "main");
        Loom(_repository, "hooks", "install");

        Commit("web/a.js");
        Ran();
        Git("push", "-q", "origin", "main");
        Assert.Equal(["web"], Ran());

        // A new branch: compared with where it split from main.
        Git("checkout", "-q", "-b", "feature");
        Commit("api/a.cs");
        Ran();
        Git("push", "-q", "origin", "feature");
        Assert.Equal(["api"], Ran());

        Git("push", "-q", "origin", "--delete", "feature");
        Assert.Empty(Ran());
    }

    [Fact]
    public void PrePush_WithNothingToCompareWith_RunsEveryTarget()
    {
        Git("init", "-q", "--bare", "../remote.git");
        Install();
        Commit("readme.md");
        Ran();

        Git("push", "-q", "../remote.git", "main");

        Assert.Equal(["api", "web"], Ran().Order());
    }

    [Fact]
    public void HooksInTheGitFolder_StillRun_BeforeLooms()
    {
        Hook("pre-commit", "echo first >> \"$HOOK_LOG\"\ntest ! -f stop");
        Hook("post-commit", "echo after >> \"$HOOK_LOG\"");
        Hook("pre-push", "echo \"push $1\" >> \"$HOOK_LOG\"\ngrep -c refs/heads/main >> \"$HOOK_LOG\"");
        Git("init", "-q", "--bare", "../remote.git");
        Git("remote", "add", "origin", "../remote.git");
        var output = Install();
        Assert.Contains("post-commit, pre-commit, pre-push", output);

        Commit("web/a.js");
        Assert.Equal(["first", "web", "after"], Ran());

        Git("push", "-q", "origin", "main");
        var ran = Ran();
        Assert.Equal(["push origin", "1"], ran.Take(2));
        Assert.Equal(["api", "web"], ran.Skip(2).Order());
    }

    [Fact]
    public void AHookInTheGitFolderThatFails_StopsLooms()
    {
        Hook("pre-commit", "echo first >> \"$HOOK_LOG\"\nexit 1");
        Install();
        Write(_repository, "web/a.js", "x");
        Git("add", ".");

        Assert.NotEqual(0, Run("git", _repository, "commit", "-q", "-m", "x").ExitCode);

        Assert.Equal(["first"], Ran());
    }

    [Fact]
    public void Install_LeavesAnotherToolsHooksAlone_UnlessForced_AndUninstallPutsThemBack()
    {
        Git("config", "core.hooksPath", ".husky/_");
        Write(_repository, "build.loom.json", Workflow);

        var (exitCode, output) = RunLoom(_repository, "hooks", "install");
        Assert.Equal(1, exitCode);
        Assert.Contains("'.husky/_' (core.hooksPath)", output);
        Assert.Equal(".husky/_", Git("config", "core.hooksPath"));

        // Twice, since the second mustn't forget what the first replaced.
        Loom(_repository, "hooks", "install", "--force");
        Loom(_repository, "hooks", "install");
        Assert.Equal(".loom/hooks", Git("config", "core.hooksPath"));

        Loom(_repository, "hooks", "uninstall");
        Assert.Equal(".husky/_", Git("config", "core.hooksPath"));
        Assert.False(Directory.Exists(Path.Combine(_repository, ".loom", "hooks")));
    }

    [Fact]
    public void Install_RemovesTheScriptOfAHookThatIsGone_ButNoOtherFile()
    {
        Install();
        Write(_repository, ".loom/hooks/post-merge", "#!/bin/sh\n# mine\n");
        Write(_repository, "build.loom.json", Workflow.Replace("\"pre-push\"", "\"commit-msg\""));

        Loom(_repository, "hooks", "install");

        Assert.Equal(
            [".gitignore", "commit-msg", "post-merge", "pre-commit"],
            Directory.GetFiles(Path.Combine(_repository, ".loom", "hooks")).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(".loom/", Git("status", "--porcelain"));

        Write(_repository, "build.loom.json", Workflow.Replace("\"pre-push\"", "\"post-merge\""));
        var (exitCode, output) = RunLoom(_repository, "hooks", "install");
        Assert.Equal(1, exitCode);
        Assert.Contains("wasn't written by Loom", output);
    }

    [Theory]
    [InlineData("LOOM_HOOKS", "0")]
    [InlineData("TF_BUILD", "True")]
    public void Hooks_CanBeTurnedOff_AndAreInCi(string variable, string value)
    {
        Install();
        _environment[variable] = value;

        Commit("web/a.js");

        Assert.Empty(Ran());
    }

    [Fact]
    public void ABranchWithoutTheWorkflow_OrTheHook_CanStillCommit()
    {
        Install();
        File.Delete(Path.Combine(_repository, "build.loom.json"));
        Assert.Contains("isn't here", Commit("web/a.js"));

        Write(_repository, "build.loom.json", """{ "targets": { "web": { "steps": [] } } }""");
        Assert.Contains("has no pre-commit hook", Commit("web/b.js"));
        Assert.Empty(Ran());
    }

    [Fact]
    public void List_SaysWhatIsNotInstalled()
    {
        Write(_repository, "build.loom.json", Workflow);
        Assert.Contains("Not installed: pre-commit, pre-push. Run 'loom hooks install build.loom.json'.", Loom(_repository, "hooks", "list"));

        Loom(_repository, "hooks", "install");

        var output = Loom(_repository, "hooks", "list");
        Assert.Contains("pre-commit  web, api", output);
        Assert.Contains("All installed.", output);
    }

    [Fact]
    public void Install_ReadsACSharpWorkflowsHooks()
    {
        var core = Path.Combine(RepositoryPaths.Root(), "src", "Loom.Core", "Loom.Core.csproj").Replace('\\', '/');

        // Outside the repository, the newest SDK installed would be used, which may not build its projects.
        File.Copy(Path.Combine(RepositoryPaths.Root(), "global.json"), Path.Combine(_repository, "global.json"));
        Write(_repository, "workflow.loom.cs", $$"""
            #:project {{core}}
            using Loom.Core;

            return await new Workflow("cs")
                .Hook("commit-msg", "note")
                .Target("note", t => t.Step("note", _ => File.AppendAllText(Environment.GetEnvironmentVariable("HOOK_LOG")!, "note\n")))
                .RunAsync(args);
            """);

        Assert.Contains("commit-msg  note", Loom(_repository, "hooks", "install"));
        Commit("a.txt");

        Assert.Equal(["note"], Ran());
    }

    [Fact]
    public void Install_ShowsWhyACSharpWorkflowDoesNotCompile()
    {
        Write(_repository, "workflow.loom.cs", "return nonsense;\n");

        var (exitCode, output) = RunLoom(_repository, "hooks", "install");

        Assert.Equal(1, exitCode);
        Assert.Contains("error CS0103", output);
        Assert.Contains("Couldn't read the hooks from 'workflow.loom.cs'", output);
    }

    [Fact]
    public void Install_IsAClearError_WhenAHookNamesAnUnknownTarget_OrThereIsNoWorkflow()
    {
        Assert.Contains("There's no *.loom.cs or *.loom.json file here", RunLoom(_repository, "hooks", "install").Output);

        Write(_repository, "build.loom.json", Workflow.Replace("\"targets\": [\"web\", \"api\"]", "\"targets\": [\"wbe\"]"));
        var (exitCode, output) = RunLoom(_repository, "hooks", "install");

        Assert.Equal(1, exitCode);
        Assert.Contains("runs 'wbe', which isn't a target", output);
        Assert.False(Directory.Exists(Path.Combine(_repository, ".loom")));
    }

    [Fact]
    public void TheScript_UsesTheRepositorysOwnLoom_AndQuotesTheWorkflow()
    {
        var script = HooksCommand.HookScript("commit-msg", ["it's/build.loom.json"], "dotnet loom");

        Assert.Contains(@"dotnet loom hooks run commit-msg 'it'\''s/build.loom.json' -- ""$@""", script);
        Assert.Contains("command -v dotnet ", script);
    }

    private string Install() => Install(Workflow);
}
