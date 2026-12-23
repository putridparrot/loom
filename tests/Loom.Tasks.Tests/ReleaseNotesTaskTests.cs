using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class ReleaseNotesTaskTests : IDisposable
{
    private const string KeepAChangelog = """
        # Changelog

        All notable changes to this project are documented here.

        ## [Unreleased]

        - Something in progress.

        ## [1.2.0] - 2024-03-01

        ### Added

        - A new task.

        ```md
        ## 9.9.9 inside a code block isn't a heading
        ```

        ### Fixed

        - A bug.

        ## [1.1.0] - 2024-01-15

        - Earlier work.

        [Unreleased]: https://example.com/compare/v1.2.0...HEAD
        [1.2.0]: https://example.com/compare/v1.1.0...v1.2.0
        [1.1.0]: https://example.com/releases/v1.1.0

        """;

    private readonly string _root = Directory.CreateTempSubdirectory("loom-release-notes-tests-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ExecuteAsync_ReadsTheLatestReleaseSkippingUnreleased()
    {
        Write("CHANGELOG.md", KeepAChangelog);
        var context = NewContext();

        await new ReleaseNotesTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("1.2.0", context.Workflow.Variables["release_version"]);
        Assert.Equal("2024-03-01", context.Workflow.Variables["release_date"]);
        Assert.Equal(
            "### Added\n\n- A new task.\n\n```md\n## 9.9.9 inside a code block isn't a heading\n```\n\n### Fixed\n\n- A bug.",
            context.Workflow.Variables["release_notes"]);
    }

    [Fact]
    public async Task ExecuteAsync_ReadsTheVersionGivenWithoutLinkDefinitions()
    {
        Write("CHANGELOG.md", KeepAChangelog);
        var context = NewContext();
        context.Workflow.Variables["git_version"] = "1.1.0";

        await new ReleaseNotesTask { Version = "$(git_version)" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("1.1.0", context.Workflow.Variables["release_version"]);
        Assert.Equal("- Earlier work.", context.Workflow.Variables["release_notes"]);
    }

    [Theory]
    [InlineData("v1.1.0")]
    [InlineData(" 1.1.0 ")]
    public async Task ExecuteAsync_IgnoresALeadingV(string version)
    {
        Write("CHANGELOG.md", KeepAChangelog);
        var context = NewContext(new() { ["version"] = version });

        await new ReleaseNotesTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("1.1.0", context.Workflow.Variables["release_version"]);
    }

    [Fact]
    public async Task ExecuteAsync_ReadsUnreleasedWhenAsked()
    {
        Write("CHANGELOG.md", KeepAChangelog);
        var context = NewContext(new() { ["version"] = "unreleased" });

        await new ReleaseNotesTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("Unreleased", context.Workflow.Variables["release_version"]);
        Assert.Equal("", context.Workflow.Variables["release_date"]);
        Assert.Equal("- Something in progress.", context.Workflow.Variables["release_notes"]);
    }

    [Fact]
    public async Task ExecuteAsync_FailsForAVersionWithoutASection()
    {
        Write("CHANGELOG.md", KeepAChangelog);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new ReleaseNotesTask { Version = "1.3.0" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("no section for version '1.3.0'", ex.Message);
        Assert.Contains("Unreleased, 1.2.0, 1.1.0", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_FailsWhenThereIsNoRelease()
    {
        Write("CHANGELOG.md", "# Changelog\n\n## Unreleased\n\n- Work.\n");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => new ReleaseNotesTask().ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("no released version", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_FailsForAMissingFile()
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => new ReleaseNotesTask().ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("doesn't exist", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_ReadsPlainHeadingsWithCrLf()
    {
        Write("docs/changes.md", "# Changelog\r\n\r\n## Unreleased\r\n\r\n## 0.5.0\r\n\r\n- Five.\r\n- More.\r\n\r\n## 0.4.0\r\n\r\n- Four.\r\n");
        var context = NewContext(new() { ["file"] = "docs/changes.md", ["variablePrefix"] = "rel_" });

        await new ReleaseNotesTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("0.5.0", context.Workflow.Variables["rel_version"]);
        Assert.Equal("- Five.\n- More.", context.Workflow.Variables["rel_notes"]);
    }

    [Theory]
    [InlineData("## v2.0.0 (2024-05-06)", "2.0.0", "2024-05-06")]
    [InlineData("## [2.0.0-beta.1] - 2024-05-06", "2.0.0-beta.1", "2024-05-06")]
    [InlineData("## 2.0 — 2024-05-06 [YANKED]", "2.0", "2024-05-06")]
    [InlineData("## [2.0.0]", "2.0.0", "")]
    public async Task ExecuteAsync_ReadsHeadingStyles(string heading, string version, string date)
    {
        Write("CHANGELOG.md", $"{heading}\n\n- Notes.\n");
        var context = NewContext();

        await new ReleaseNotesTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(version, context.Workflow.Variables["release_version"]);
        Assert.Equal(date, context.Workflow.Variables["release_date"]);
    }

    [Fact]
    public async Task ExecuteAsync_EndsASectionAtAHeadingThatIsNotAVersion()
    {
        Write("CHANGELOG.md", "## 1.0.0\n\n- One.\n\n## Older releases\n\nSee the wiki.\n");
        var context = NewContext();

        await new ReleaseNotesTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("- One.", context.Workflow.Variables["release_notes"]);
    }

    [Fact]
    public async Task ExecuteAsync_WritesTheNotesFile()
    {
        Write("CHANGELOG.md", KeepAChangelog);

        await new ReleaseNotesTask { Version = "1.1.0", NotesFile = "artifacts/notes.md" }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal("- Earlier work.\n", File.ReadAllText(Path.Combine(_root, "artifacts", "notes.md")));
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotOverwriteAVariableGivenOnTheCommandLine()
    {
        Write("CHANGELOG.md", KeepAChangelog);
        var context = new StepContext
        {
            Workflow = new WorkflowContext
            {
                WorkingDirectory = _root,
                Logger = NullLogger.Instance,
                VariableOverrides = new Dictionary<string, string> { ["release_version"] = "9.9.9" },
            },
            DisplayName = "release-notes",
            Inputs = new Dictionary<string, string>(),
        };
        context.Workflow.Variables["release_version"] = "9.9.9";

        await new ReleaseNotesTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("9.9.9", context.Workflow.Variables["release_version"]);
        Assert.Equal("2024-03-01", context.Workflow.Variables["release_date"]);
    }

    [Fact]
    public void VariablesSet_UsesThePrefix()
    {
        Assert.Equal(["release_version", "release_date", "release_notes"], new ReleaseNotesTask().VariablesSet(new Dictionary<string, string>()));
        Assert.Equal(["r_version", "r_date", "r_notes"], new ReleaseNotesTask { VariablePrefix = "r_" }.VariablesSet(new Dictionary<string, string>()));
    }

    [Fact]
    public void Parse_ReadsThisRepositorysChangelog()
    {
        // The "release" target in workflow.loom.cs reads this file, so it must keep parsing, whether
        // or not it currently starts with an Unreleased section.
        var sections = ReleaseNotesTask.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "CHANGELOG.md")));

        Assert.Contains(sections, section => section.Version == "0.5.0" && section.Notes.Contains("IProcessRunner", StringComparison.Ordinal));
        Assert.Contains(sections, section => section.Version == "0.2.0" && section.Notes.Contains("### Tasks", StringComparison.Ordinal));
        Assert.All(sections, section => Assert.False(string.IsNullOrWhiteSpace(section.Notes), $"{section.Version} has no notes"));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Loom.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Loom.slnx not found above the test output.");
    }

    private void Write(string relative, string content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private StepContext NewContext(Dictionary<string, string>? inputs = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance },
        DisplayName = "release-notes",
        Inputs = inputs ?? [],
    };
}
