namespace Loom.Cli.Tests;

/// <summary>Several workflows with hooks in one repository, and being told when they aren't installed.</summary>
public sealed class HookWorkflowsTests : HookRepository
{
    // One target that says which files it's about and one that doesn't.
    private static string Project(string name, string hook = "pre-commit") => $$"""
        {
          "name": "{{name}}",
          "hooks": { "{{hook}}": { "targets": ["code", "any"] } },
          "targets": {
            "code": { "paths": ["src/**"], "steps": [{ "task": "exec", "inputs": { "command": "sh", "arguments": ["-c", "echo {{name}}-code >> \"$HOOK_LOG\""] } }] },
            "any": { "steps": [{ "task": "exec", "inputs": { "command": "sh", "arguments": ["-c", "for f; do echo {{name}}-any $f >> \"$HOOK_LOG\"; done", "sh", "$(hook.files)"] } }] }
          }
        }
        """;

    private void Projects(string apiHook = "pre-commit")
    {
        Write(_repository, "apps/web/web.loom.json", Project("web"));
        Write(_repository, "apps/the api/api.loom.json", Project("api", apiHook));
        Git("add", ".");
        Git("commit", "-q", "-m", "workflows");
    }

    [Fact]
    public void EachWorkflow_RunsForItsOwnFolder()
    {
        Projects();
        Loom(_repository, "hooks", "install", "apps/web/web.loom.json", "apps/the api/api.loom.json");

        Commit("apps/web/src/a.js");
        Assert.Equal(["web-any src/a.js", "web-code"], Ran().Order(StringComparer.Ordinal));

        Commit("apps/the api/src/a.cs");
        Assert.Equal(["api-any src/a.cs", "api-code"], Ran().Order(StringComparer.Ordinal));

        // A file in neither: only a target that doesn't say what it's about can be for it.
        Commit("readme.md");
        Assert.Equal(["api-any ../../readme.md", "web-any ../../readme.md"], Ran().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AWorkflowAtTheRoot_IsAboutEveryFolder()
    {
        Projects();
        Write(_repository, "build.loom.json", Project("root"));
        Loom(_repository, "hooks", "install", "apps/web/web.loom.json", "build.loom.json");

        Commit("apps/web/src/a.js");

        Assert.Equal(["root-any apps/web/src/a.js", "web-any src/a.js", "web-code"], Ran().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Install_KeepsTheWorkflowsAlreadyInstalled_UntilTheyAreGone()
    {
        Projects(apiHook: "pre-push");
        Loom(_repository, "hooks", "install", "apps/web/web.loom.json");

        var output = Loom(Path.Combine(_repository, "apps", "the api"), "hooks", "install");
        Assert.Contains("apps/web/web.loom.json:", output);
        Assert.Contains("apps/the api/api.loom.json:", output);
        Assert.Contains("All installed.", Loom(_repository, "hooks", "list"));

        File.Delete(Path.Combine(_repository, "apps/web/web.loom.json"));
        Assert.DoesNotContain("web.loom.json", Loom(_repository, "hooks", "install"));
        Assert.False(File.Exists(Path.Combine(_repository, ".loom/hooks/pre-commit")));

        Loom(_repository, "hooks", "uninstall");
        Assert.NotEqual(0, Run("git", _repository, "config", "--get-all", "loom.hooksWorkflow").ExitCode);
    }

    [Fact]
    public void PrePush_GivesEachWorkflowWhatIsBeingPushed()
    {
        Projects(apiHook: "pre-push");
        Write(_repository, "apps/web/web.loom.json", Project("web", "pre-push"));
        Loom(_repository, "hooks", "install", "apps/web/web.loom.json", "apps/the api/api.loom.json");
        Git("init", "-q", "--bare", "../remote.git");
        Git("remote", "add", "origin", "../remote.git");
        Git("push", "-q", "--no-verify", "origin", "main");
        Commit("apps/web/src/a.js", "apps/the api/src/a.cs");
        Ran();

        Git("push", "-q", "origin", "main");

        Assert.Equal(["api-any src/a.cs", "api-code", "web-any src/a.js", "web-code"], Ran().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ARun_SaysWhenTheHooksAreNotInstalled()
    {
        Projects();
        string[] run = ["run", "apps/web/web.loom.json", "--target", "code"];
        const string warning = "git hooks aren't installed in this clone: pre-commit. To install them, run: loom hooks install apps/web/web.loom.json";

        Assert.Contains(warning, Loom(_repository, run));

        // Another project's being installed doesn't install this one's.
        Loom(_repository, "hooks", "install", "apps/the api/api.loom.json");
        Assert.Contains(warning, Loom(_repository, run));

        Loom(_repository, "hooks", "install", "apps/web/web.loom.json");
        Assert.DoesNotContain("aren't installed", Loom(_repository, run));
        Assert.DoesNotContain("aren't installed", Commit("apps/web/src/a.js"));
    }

    [Theory]
    [InlineData("LOOM_HOOKS", "0")]
    [InlineData("GITHUB_ACTIONS", "true")]
    public void ARun_DoesNotMentionHooks_WhereTheyAreOff(string variable, string value)
    {
        Projects();
        _environment[variable] = value;

        Assert.DoesNotContain("aren't installed", Loom(_repository, "run", "apps/web/web.loom.json", "--target", "code"));
    }

    [Fact]
    public void ARun_DoesNotMentionHooks_WhenAnotherToolHasThem_OrOutsideARepository()
    {
        Projects();
        Git("config", "core.hooksPath", ".husky/_");
        Assert.DoesNotContain("aren't installed", Loom(_repository, "run", "apps/web/web.loom.json", "--target", "code"));

        Write(_root, "plain/web.loom.json", Project("web"));
        Assert.DoesNotContain("aren't installed", Loom(Path.Combine(_root, "plain"), "run", "web.loom.json", "--target", "code"));
    }
}
