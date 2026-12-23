using Loom.Core;
using Loom.Testing;

namespace Loom.Tasks.Azure.Tests;

public class AcrCleanTagsTaskTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static string Tag(string name, string digest, int daysAgo) =>
        $$"""{ "name": "{{name}}", "digest": "sha256:{{digest}}", "lastUpdateTime": "{{Now.AddDays(-daysAgo):O}}", "createdTime": "2020-01-01T00:00:00Z", "signed": false }""";

    private static string Tags(params string[] tags) => "[" + string.Join(", ", tags) + "]";

    // Newest first: 1.4 (and latest, the same image) 1 day old, then 1.3, 1.2, 1.1, 1.0 at 10, 20, 30, 40 days.
    private static readonly string FiveVersions = Tags(
        Tag("1.0", "a0", 40),
        Tag("1.4", "a4", 1),
        Tag("latest", "a4", 1),
        Tag("1.2", "a2", 20),
        Tag("1.1", "a1", 30),
        Tag("1.3", "a3", 10));

    private static TaskHarness HarnessWith(string json)
    {
        var harness = new TaskHarness();
        harness.Processes.RespondWhenArgument("show-tags", output: json);
        return harness;
    }

    private static AcrCleanTagsTask Clean(int? keep = null, int? olderThanDays = null, IReadOnlyList<InputString>? keepTags = null, bool? deleteImages = null, bool? dryRun = null) => new()
    {
        Registry = "myregistry.azurecr.io",
        Repositories = ["myapp"],
        Keep = keep,
        OlderThanDays = olderThanDays,
        KeepTags = keepTags,
        DeleteImages = deleteImages,
        DryRun = dryRun,
        Clock = () => Now,
    };

    private static IReadOnlyList<string> Changes(TaskHarness harness) =>
        [.. harness.Processes.CommandLines.Where(line => !line.Contains("show-tags"))];

    [Fact]
    public async Task ListsTheTags_WithTheRegistrysName()
    {
        var harness = HarnessWith(FiveVersions);

        await harness.RunAsync(Clean(keep: 10));

        Assert.Equal(
            "az acr repository show-tags --name myregistry --repository myapp --detail --output json",
            harness.Processes.CommandLines[0]);
        Assert.Empty(Changes(harness));
    }

    [Fact]
    public async Task Keep_KeepsTheNewestTags_AndUntagsTheRest_NewestFirst()
    {
        var harness = HarnessWith(FiveVersions);

        await harness.RunAsync(Clean(keep: 3));

        Assert.Equal(
            [
                "az acr repository untag --name myregistry --image myapp:1.2",
                "az acr repository untag --name myregistry --image myapp:1.1",
                "az acr repository untag --name myregistry --image myapp:1.0",
            ],
            Changes(harness));
        Assert.Contains(harness.Logger.Messages, m => m.Contains("myapp: deleted 3 of 6 tag(s) (0 image(s)), keeping 3."));
    }

    [Fact]
    public async Task OlderThanDays_OnlyDeletesOlderTags()
    {
        var harness = HarnessWith(FiveVersions);

        await harness.RunAsync(Clean(olderThanDays: 25));

        Assert.Equal(
            [
                "az acr repository untag --name myregistry --image myapp:1.1",
                "az acr repository untag --name myregistry --image myapp:1.0",
            ],
            Changes(harness));
    }

    [Fact]
    public async Task KeepAndOlderThanDays_BothHaveToAllowIt()
    {
        var harness = HarnessWith(FiveVersions);

        // keep 1 would take 1.3 and older; only 1.1 and 1.0 are over 25 days old.
        await harness.RunAsync(Clean(keep: 1, olderThanDays: 25));

        Assert.Equal(
            [
                "az acr repository untag --name myregistry --image myapp:1.1",
                "az acr repository untag --name myregistry --image myapp:1.0",
            ],
            Changes(harness));
    }

    [Fact]
    public async Task KeepTags_AreNeverDeleted_AndMatchWildcards()
    {
        var harness = HarnessWith(Tags(Tag("latest", "b0", 90), Tag("v1.0", "b1", 90), Tag("v2.0", "b2", 90), Tag("ci-17", "b3", 90), Tag("ci-170", "b4", 90)));

        await harness.RunAsync(Clean(keep: 0, keepTags: ["latest", "v*", "ci-1?"]));

        Assert.Equal(["az acr repository untag --name myregistry --image myapp:ci-170"], Changes(harness));
    }

    [Fact]
    public async Task DeleteImages_DeletesAnImageOnlyWhenAllItsTagsAreGoing()
    {
        // a2 has 1.2 alone; a0 has 1.0 and old; a1 has 1.1 and stable, which is kept.
        var harness = HarnessWith(Tags(
            Tag("1.3", "a3", 1),
            Tag("1.2", "a2", 20),
            Tag("1.1", "a1", 30),
            Tag("stable", "a1", 30),
            Tag("1.0", "a0", 40),
            Tag("old", "a0", 40)));

        await harness.RunAsync(Clean(keep: 1, keepTags: ["stable"], deleteImages: true));

        Assert.Equal(
            [
                "az acr repository delete --name myregistry --image myapp@sha256:a2 --yes",
                "az acr repository delete --name myregistry --image myapp@sha256:a0 --yes",
                "az acr repository untag --name myregistry --image myapp:1.1",
            ],
            Changes(harness));
        Assert.Contains(harness.Logger.Messages, m => m.Contains("myapp: deleted 4 of 6 tag(s) (2 image(s)), keeping 2."));
    }

    [Fact]
    public async Task DeleteImages_NeverDeletesTheImageOfAKeptTag()
    {
        // latest and 1.4 share an image: keeping 1 keeps one of them, so the image stays.
        var harness = HarnessWith(FiveVersions);

        await harness.RunAsync(Clean(keep: 1, deleteImages: true));

        var changes = Changes(harness);
        Assert.DoesNotContain(changes, line => line.Contains("sha256:a4"));
        Assert.Single(changes, line => line.EndsWith("untag --name myregistry --image myapp:latest", StringComparison.Ordinal)
            || line.EndsWith("untag --name myregistry --image myapp:1.4", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DryRun_OnlyLogsWhatWouldGo()
    {
        var harness = HarnessWith(FiveVersions);

        await harness.RunAsync(Clean(keep: 3, dryRun: true));

        Assert.Empty(Changes(harness));
        Assert.Contains(harness.Logger.Messages, m => m.Contains("Would delete tag myapp:1.0."));
        Assert.Contains(harness.Logger.Messages, m => m.Contains("myapp: would delete 3 of 6 tag(s) (0 image(s)), keeping 3."));
    }

    [Fact]
    public async Task EachRepository_IsCleanedOnItsOwn()
    {
        var harness = new TaskHarness();
        harness.Processes
            .Respond(r => r.Arguments.Contains("show-tags") && r.Arguments.Contains("web"), output: Tags(Tag("w1", "w1", 5), Tag("w2", "w2", 1)))
            .Respond(r => r.Arguments.Contains("show-tags") && r.Arguments.Contains("api"), output: Tags(Tag("a1", "x1", 5), Tag("a2", "x2", 1)));

        await harness.RunAsync(new AcrCleanTagsTask { Registry = "myregistry", Repositories = ["web", "api"], Keep = 1, Clock = () => Now });

        Assert.Equal(
            [
                "az acr repository untag --name myregistry --image web:w1",
                "az acr repository untag --name myregistry --image api:a1",
            ],
            Changes(harness));
    }

    [Fact]
    public async Task TakesItsOptionsAsInputs()
    {
        var harness = new TaskHarness()
            .WithInput("registry", "myregistry")
            .WithInput("repository", ["myapp"])
            .WithInput("keep", "4")
            .WithInput("keepTags", ["latest"])
            .WithInput("deleteImages", "true");
        harness.Processes.RespondWhenArgument("show-tags", output: FiveVersions);

        await harness.RunAsync(new AcrCleanTagsTask());

        // Newest four are 1.4, latest, 1.3, 1.2 (1.4 and latest tie, so by name); 1.1 and 1.0 have images of their own.
        Assert.Equal(
            [
                "az acr repository delete --name myregistry --image myapp@sha256:a1 --yes",
                "az acr repository delete --name myregistry --image myapp@sha256:a0 --yes",
            ],
            Changes(harness));
    }

    [Fact]
    public async Task NeitherKeepNorOlderThanDays_IsAnError_BeforeAnythingRuns()
    {
        var harness = HarnessWith(FiveVersions);

        var error = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(Clean()));

        Assert.Contains("give keep, olderThanDays or both", error.Message);
        Assert.Empty(harness.Processes.Requests);
    }

    [Theory]
    [InlineData(-1, null)]
    [InlineData(null, -1)]
    public async Task NegativeNumbers_AreAnError(int? keep, int? olderThanDays)
    {
        var harness = HarnessWith(FiveVersions);

        var error = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(Clean(keep, olderThanDays)));

        Assert.Contains("can't be negative", error.Message);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{ "name": "x" }""")]
    [InlineData("""[{ "digest": "sha256:a" }]""")]
    [InlineData("""[{ "name": "x", "digest": "sha256:a" }]""")]
    public async Task UnexpectedTagListing_FailsTheStep_WithoutChangingAnything(string output)
    {
        var harness = HarnessWith(output);

        await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(Clean(keep: 0)));

        Assert.Empty(Changes(harness));
    }

    [Fact]
    public async Task AzFailure_IsReportedWithWhatAzSaid()
    {
        var harness = new TaskHarness();
        harness.Processes.RespondWhenArgument("show-tags", exitCode: 1, error: "ERROR: repository 'myapp' is not found.");

        var error = await Assert.ThrowsAsync<LoomTaskException>(() => harness.RunAsync(Clean(keep: 1)));

        Assert.Contains("'az acr repository show-tags' exited with code 1: ERROR: repository 'myapp' is not found.", error.Message);
    }

    [Fact]
    public async Task ACreatedTimeOnly_IsUsedWhenThereIsNoLastUpdateTime()
    {
        var harness = HarnessWith($$"""[{ "name": "old", "digest": "sha256:a", "createdTime": "{{Now.AddDays(-50):O}}" }, { "name": "new", "digest": "sha256:b", "createdTime": "{{Now:O}}" }]""");

        await harness.RunAsync(Clean(olderThanDays: 30));

        Assert.Equal(["az acr repository untag --name myregistry --image myapp:old"], Changes(harness));
    }
}
