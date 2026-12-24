using System.Text.Json;

namespace Loom.Cli.Tests;

/// <summary>What a hook's targets do with its files: <c>$(hook.files)</c>, <c>$(hook.message_file)</c> and <c>restage</c>.</summary>
public sealed class HookFilesTests : HookRepository
{
    // Notes each argument it's given on a line of its own.
    private const string Note = "for file; do echo \"$file\" >> \"$HOOK_LOG\"; done";

    // A formatter that puts files in capitals.
    private const string Format = "for file; do tr a-z A-Z < \"$file\" > \"$file.tmp\" && mv \"$file.tmp\" \"$file\"; done";

    private static object Sh(string script, params string[] arguments) =>
        new { task = "exec", inputs = new { command = "sh", arguments = (string[])["-c", script, "sh", .. arguments] } };

    private static string Workflow(string hook, object target, bool restage = false) => JsonSerializer.Serialize(new
    {
        hooks = new Dictionary<string, object> { [hook] = new { targets = (string[])["web"], restage } },
        targets = new { web = target },
    });

    private static string Formatter(string script = Format, bool restage = true) =>
        Workflow("pre-commit", new { paths = (string[])["web/**"], steps = (object[])[Sh(script, "$(hook.files)")] }, restage);

    private string Committed(string file) => Git("show", "HEAD:" + file);

    [Fact]
    public void HookFiles_AreTheTargetsStagedFiles_WithoutDeletedOnes_EachWhole()
    {
        Install(Formatter(Note, restage: false));
        Commit("web/old.js", "web/kept.js");
        Ran();

        Git("rm", "-q", "web/old.js");
        Commit("web/a b.js", "web/$(x) café.js", "api/a.cs");

        Assert.Equal(["web/$(x) café.js", "web/a b.js"], Ran().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void HookFiles_AreRelativeToTheFolderTheStepRunsIn()
    {
        Install(Workflow("pre-commit", new
        {
            steps = (object[])[new { task = "exec", inputs = new { command = "sh", workingDirectory = "web", arguments = "note.sh $(hook.files)" } }],
        }));
        Write(_repository, "web/note.sh", Note + "\n");

        Commit("web/-a.js", "top.js");

        Assert.Equal(["../top.js", "./-a.js"], Ran().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AStepForTheHooksFiles_IsSkipped_WhenNoneAreItsOwn()
    {
        Install(Formatter(Note, restage: false));
        Commit("web/a.js");
        Ran();

        // Only a deleted file: the target is affected, but there's nothing to give the step.
        Git("rm", "-q", "web/a.js");
        Git("commit", "-q", "-m", "gone");

        Assert.Empty(Ran());
    }

    [Theory]
    [InlineData("commit", "-q", "-m", "x")]
    [InlineData("commit", "-q", "-a", "-m", "x")]
    [InlineData("commit", "-q", "-m", "x", "web/a.js")]
    public void Restage_AddsWhatTheTargetsChanged_ToTheCommit(params string[] commit)
    {
        Install(Formatter());
        Commit("web/a.js");
        Write(_repository, "web/a.js", "changed\n");
        if (commit.Length == 4)
        {
            Git("add", "web/a.js");
        }

        var output = Git(commit);

        Assert.Equal("CHANGED", Committed("web/a.js"));
        Assert.Contains("added what the targets changed to the commit: web/a.js", output);
        Assert.Empty(Git("status", "--porcelain"));
    }

    [Fact]
    public void Restage_LeavesOtherChangesOutOfTheCommit()
    {
        Install(Formatter());
        Commit("web/other.js");
        Write(_repository, "web/other.js", "unstaged\n");

        Commit("web/a.js");

        Assert.Equal("WEB/A.JS", Committed("web/a.js"));
        Assert.Equal("WEB/OTHER.JS", Committed("web/other.js"));
        Assert.Equal("unstaged\n", File.ReadAllText(Path.Combine(_repository, "web/other.js")));
    }

    [Fact]
    public void Restage_StopsTheCommit_WhenATargetChangesAPartlyStagedFile()
    {
        Install(Formatter());
        Write(_repository, "web/a.js", "staged\n");
        Git("add", ".");
        Write(_repository, "web/a.js", "staged\nnot staged\n");

        var (exitCode, output) = Run("git", _repository, "commit", "-q", "-m", "x");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("web/a.js, which also has changes you haven't staged", output);
        Assert.Equal("staged", Git("show", ":web/a.js"));
    }

    [Fact]
    public void Restage_AllowsAPartlyStagedFile_ThatNoTargetChanges()
    {
        Install(Formatter(Note));
        Write(_repository, "web/a.js", "staged\n");
        Git("add", ".");
        Write(_repository, "web/a.js", "not staged\n");

        Git("commit", "-q", "-m", "x");

        Assert.Equal("staged", Committed("web/a.js"));
    }

    [Fact]
    public void WithoutRestage_TheCommitIsAsStaged()
    {
        Install(Formatter(restage: false));

        Commit("web/a.js");

        Assert.Equal("web/a.js", Committed("web/a.js"));
        Assert.Contains("web/a.js", Git("status", "--porcelain"));
    }

    [Fact]
    public void TheMessageFile_CanBeReadAndChanged_FromAWorkflowInASubfolder()
    {
        Write(_repository, "sub/build.loom.json", Workflow("commit-msg", new { steps = (object[])[Sh("cat \"$1\" >> \"$HOOK_LOG\"; echo more >> \"$1\"", "$(hook.message_file)")] }));
        Loom(Path.Combine(_repository, "sub"), "hooks", "install");

        Commit("a.txt");

        Assert.Equal("files", Ran()[0]);
        Assert.Equal("files more", Git("log", "-1", "--format=%s"));
    }

    [Fact]
    public void CommitMessage_StopsACommitWhoseMessageIsWrong()
    {
        Install(Workflow("commit-msg", new { steps = (object[])[new { task = "commit-message", inputs = new { types = (string[])["feat", "fix"] } }] }));

        Git("commit", "-q", "--allow-empty", "-m", "feat: café");
        var (exitCode, output) = Run("git", _repository, "commit", "-q", "--allow-empty", "-m", "added a café");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("\"feat: added a café\"", output);
        Assert.Equal("feat: café", Git("log", "-1", "--format=%s"));
    }

    [Fact]
    public void AHook_ShowsALinePerTarget_AndATargetsOutputOnlyWhenItFails()
    {
        Install(Workflow("pre-commit", new { steps = (object[])[Sh("echo the detail; test ! -f broken")] }));

        var passed = Commit("a.txt");
        Assert.DoesNotContain("the detail", passed);
        Assert.Contains("web  succeeded in", passed);
        Assert.Equal(2, passed.Split('\n').Length);

        Assert.Contains("the detail", Loom(_repository, "hooks", "run", "pre-commit", "--verbose"));

        Write(_repository, "broken", "x");
        Git("add", ".");
        var (exitCode, failed) = Run("git", _repository, "commit", "-q", "-m", "x");
        Assert.NotEqual(0, exitCode);
        Assert.Contains("the detail", failed);
        Assert.Contains("web  failed", failed);
    }
}
