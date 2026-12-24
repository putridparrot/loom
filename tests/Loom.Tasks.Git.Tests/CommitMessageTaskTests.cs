using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Git.Tests;

public sealed class CommitMessageTaskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-commit-message-tests-").FullName;

    public CommitMessageTaskTests() => GitTestRepository.InitWithOneCommit(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Theory]
    [InlineData("feat: add paging", "feat", null, false, "add paging")]
    [InlineData("fix(api): stop at the last page", "fix", "api", false, "stop at the last page")]
    [InlineData("feat(api)!: drop v1", "feat", "api", true, "drop v1")]
    [InlineData("refactor!: drop v1", "refactor", null, true, "drop v1")]
    [InlineData("Merged PR 12: feat(api): add paging", "feat", "api", false, "add paging")]
    [InlineData("feat: x\n\nBREAKING CHANGE: y is gone", "feat", null, true, "x")]
    [InlineData("feat: x\n\nmore\n\nBREAKING-CHANGE: y is gone", "feat", null, true, "x")]
    [InlineData("feat: x\n\nThis isn't a BREAKING CHANGE: at all", "feat", null, false, "x")]
    public void Parse_ReadsAConventionalCommit(string message, string type, string? scope, bool breaking, string subject) =>
        Assert.Equal(new ConventionalCommit(type, scope, breaking, subject), ConventionalCommit.Parse(message)! with { BreakingNote = null });

    [Theory]
    [InlineData("feat!: x", null)]
    [InlineData("feat: x\n\nBREAKING CHANGE: y is gone", "y is gone")]
    [InlineData("feat: x\r\n\r\nBREAKING CHANGE: y is gone.\r\nUse z.\r\nReviewed-by: Z\r\n", "y is gone. Use z.")]
    [InlineData("feat: x\n\nBREAKING CHANGE: y is gone\n\nmore", "y is gone")]
    public void Parse_ReadsWhatBreaks(string message, string? note) => Assert.Equal(note, ConventionalCommit.Parse(message)!.BreakingNote);

    [Theory]
    [InlineData("add paging")]
    [InlineData("feat:add paging")]
    [InlineData("feat add paging")]
    [InlineData("feat(): add paging")]
    [InlineData("feat (api): add paging")]
    [InlineData("feat: ")]
    [InlineData("")]
    public void Parse_IsNull_ForAnythingElse(string message) => Assert.Null(ConventionalCommit.Parse(message));

    [Theory]
    [InlineData("Merge branch 'main' into feature")]
    [InlineData("Merge remote-tracking branch 'origin/main'")]
    [InlineData("Merge pull request #1 from a/b")]
    [InlineData("Merged PR 12: Add paging")]
    [InlineData("Revert \"feat: add paging\"")]
    [InlineData("fixup! feat: add paging")]
    public Task AMessageGitWrites_Passes(string message) => CheckAsync(message);

    [Theory]
    [InlineData("Merge the two lists")]
    [InlineData("Revert paging")]
    public Task AMessageThatOnlyLooksLikeOne_Fails(string message) => FailsAsync(message);

    [Fact]
    public async Task AMessageWithoutAType_SaysWhatToWrite()
    {
        var error = await FailsAsync("add paging", new CommitMessageTask { Types = ["feat", "fix"], Scopes = ["api"] });

        Assert.Contains("such as \"feat(api): add paging\"", error);
        Assert.Contains("The types are feat, fix.", error);
        Assert.Contains("such as \"feat: add paging\"", await FailsAsync("add paging"));
    }

    [Fact]
    public async Task EveryProblem_IsReportedAtOnce()
    {
        var error = await FailsAsync("wip(app): " + new string('x', 20), new CommitMessageTask { Scopes = ["api", "web"], MaxLength = 20 });

        Assert.Contains("'wip' isn't one of the types", error);
        Assert.Contains("'app' isn't one of the scopes. The scopes are api, web.", error);
        Assert.Contains("has 30 characters, and can have 20", error);
    }

    [Fact]
    public async Task Scopes_CanBeSeveral_AndAreOptionalUnlessRequired()
    {
        await CheckAsync("feat: x", new CommitMessageTask { Scopes = ["api", "web"] });
        await CheckAsync("feat(api, web): x", new CommitMessageTask { Scopes = ["api", "web"], RequireScope = true });
        Assert.Contains("'db'", await FailsAsync("feat(api,db): x", new CommitMessageTask { Scopes = ["api", "web"] }));
        Assert.Contains("feat(api): x", await FailsAsync("feat: x", new CommitMessageTask { Scopes = ["api", "web"], RequireScope = true }));
    }

    [Fact]
    public async Task TheLength_IsTheFirstLinesAlone_InCharacters()
    {
        await CheckAsync("feat: 🎉é\n\n" + new string('x', 200), new CommitMessageTask { MaxLength = 8 });
        await FailsAsync("feat: 🎉éx", new CommitMessageTask { MaxLength = 8 });
    }

    [Fact]
    public async Task CommentsAndTheVerboseDiff_ArentPartOfTheMessage()
    {
        await CheckAsync("\n# Please enter the message\nfeat: x\r\n# ------------------------ >8 ------------------------\ndiff --git\n");
        Assert.Contains("empty", await FailsAsync("# Please enter the message\n"));

        GitTestRepository.RunGit(_root, "config", "core.commentChar", ";");
        await CheckAsync("; Please enter the message\nfeat: x\n");
    }

    [Fact]
    public async Task Since_ChecksTheBranchesCommits_ButNotItsMergesOrOlderOnes()
    {
        GitTestRepository.RunGit(_root, "checkout", "-q", "-b", "feature");
        Commit("feat: paging – café 🎉");
        await SinceAsync("main", maxLength: 22);

        GitTestRepository.RunGit(_root, "checkout", "-q", "main");
        Commit("not checked, being on main");
        GitTestRepository.RunGit(_root, "checkout", "-q", "feature");
        GitTestRepository.RunGit(_root, "merge", "-q", "-m", "a merge", "main");
        await SinceAsync("main");

        Commit("added paging");
        var error = await Assert.ThrowsAsync<LoomTaskException>(() => SinceAsync("main"));
        Assert.Contains("1 of the 2 commit(s) since main", error.Message);
    }

    [Fact]
    public async Task Since_FailsForABranchThatIsntThere_AndIsNeverAnOption()
    {
        await Assert.ThrowsAsync<LoomTaskException>(() => SinceAsync("nowhere"));
        await Assert.ThrowsAsync<LoomTaskException>(() => SinceAsync("--output=made"));
        Assert.Empty(Directory.GetFiles(_root, "made*"));
    }

    [Fact]
    public async Task WithNothingToCheck_SaysHow()
    {
        var error = await Assert.ThrowsAsync<LoomTaskException>(() => new CommitMessageTask().ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("commit-msg hook", error.Message);
        Assert.Contains("'since'", error.Message);
    }

    [Fact]
    public async Task Json_TakesTypesAsAListOrAString()
    {
        var file = WriteMessage("wip: x");
        await new CommitMessageTask().ExecuteAsync(NewContext(file, inputs: new() { ["types"] = "feat, wip" }), CancellationToken.None);
        await new CommitMessageTask().ExecuteAsync(NewContext(file, lists: new() { ["types"] = ["feat", "wip"] }), CancellationToken.None);
    }

    private void Commit(string message) => GitTestRepository.RunGit(_root, "commit", "-q", "--allow-empty", "-m", message);

    private Task SinceAsync(string since, int? maxLength = null) =>
        new CommitMessageTask { Since = since, MaxLength = maxLength }.ExecuteAsync(NewContext(), CancellationToken.None);

    // The hook's message wins over Since, so one target does for both.
    private Task CheckAsync(string message, CommitMessageTask? task = null) =>
        (task ?? new CommitMessageTask { Since = "nowhere" }).ExecuteAsync(NewContext(WriteMessage(message)), CancellationToken.None);

    private async Task<string> FailsAsync(string message, CommitMessageTask? task = null) =>
        (await Assert.ThrowsAsync<LoomTaskException>(() => CheckAsync(message, task))).Message;

    private string WriteMessage(string message)
    {
        var file = Path.Combine(_root, ".git", "COMMIT_EDITMSG");
        File.WriteAllText(file, message);
        return file;
    }

    private StepContext NewContext(string? messageFile = null, Dictionary<string, string>? inputs = null, Dictionary<string, IReadOnlyList<string>>? lists = null)
    {
        var workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance };
        if (messageFile is not null)
        {
            workflow.Variables["hook.message_file"] = messageFile;
        }

        return new StepContext { Workflow = workflow, DisplayName = "commit-message", Inputs = inputs ?? [], ListInputs = lists ?? [] };
    }
}
