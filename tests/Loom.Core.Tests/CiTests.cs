using Loom.Testing;
using Microsoft.Extensions.Logging;

namespace Loom.Core.Tests;

public class CiTests
{
    [Theory]
    [InlineData("auto", null)]
    [InlineData("none", CiSystem.None)]
    [InlineData("azure", CiSystem.AzurePipelines)]
    [InlineData("GitHub", CiSystem.GitHubActions)]
    public void Parse_ReadsCi(string value, CiSystem? expected) =>
        Assert.Equal(expected, RunArguments.Parse(["--ci", value]).Ci);

    [Fact]
    public void Parse_KeepsAdoAndNoAdo()
    {
        Assert.Equal(CiSystem.AzurePipelines, RunArguments.Parse(["--ado"]).Ci);
        Assert.Equal(CiSystem.None, RunArguments.Parse(["--no-ado"]).Ci);
    }

    [Fact]
    public void Parse_RejectsAnUnknownCi() =>
        Assert.Contains("auto, none, azure or github", Assert.Throws<LoomException>(() => RunArguments.Parse(["--ci", "jenkins"])).Message);

    [Fact]
    public void Detect_RecognizesAzurePipelinesAndGitHubActions()
    {
        try
        {
            Environment.SetEnvironmentVariable("GITHUB_ACTIONS", "true");
            Assert.Equal(CiSystem.GitHubActions, CiEnvironment.Detect());

            Environment.SetEnvironmentVariable("TF_BUILD", "True");
            Assert.Equal(CiSystem.AzurePipelines, CiEnvironment.Detect());

            Environment.SetEnvironmentVariable("TF_BUILD", null);
            Environment.SetEnvironmentVariable("GITHUB_ACTIONS", null);
            Assert.Equal(CiSystem.None, CiEnvironment.Detect());
        }
        finally
        {
            Environment.SetEnvironmentVariable("TF_BUILD", null);
            Environment.SetEnvironmentVariable("GITHUB_ACTIONS", null);
        }
    }

    [Fact]
    public async Task GitHub_AnnotatesAFailureAndGroupsEachStep()
    {
        var workflow = new Workflow("test")
            .Step("Compile", _ => { })
            .Step("Lint", _ => throw new LoomTaskException("100% broken\nsecond line"));

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(1, await workflow.RunAsync(["--ci", "github"])));
        var lines = Lines(output);

        Assert.Contains("::error::Lint: 100%25 broken%0Asecond line", lines);
        Assert.Equal(["::group::Compile", "::endgroup::", "::group::Lint", "::endgroup::"], lines.Where(l => l.StartsWith("::") && !l.StartsWith("::error")));

        // The step's own log line sits inside its group.
        var compileGroup = lines.IndexOf("::group::Compile");
        Assert.EndsWith("info: ==> Compile", lines[compileGroup + 1]);
    }

    [Fact]
    public async Task GitHub_WarnsWhenATargetIsSkippedForAFailedDependency()
    {
        var workflow = new Workflow("test")
            .ContinueOnError()
            .Target("build", t => t.Step("build", _ => throw new LoomTaskException("boom")))
            .Target("test", t => t.DependsOn("build").Step("test", _ => { }))
            .DefaultTarget("test");

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--ci", "github"]));

        Assert.Contains("::warning::Skipping target 'test': a dependency failed.", Lines(output));
    }

    [Fact]
    public async Task Azure_GroupsEachStep()
    {
        var workflow = new Workflow("test").Step("Compile", _ => { });

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--ci", "azure"]));

        Assert.Equal(["##[group]Compile", "##[endgroup]"], Lines(output).Where(l => l.StartsWith("##[")));
    }

    [Fact]
    public async Task Groups_AreDetectedFromTheEnvironment()
    {
        try
        {
            Environment.SetEnvironmentVariable("GITHUB_ACTIONS", "true");
            var workflow = new Workflow("test").Step("Compile", _ => { });

            var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync([]));

            Assert.Contains("::group::Compile", Lines(output));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUB_ACTIONS", null);
        }
    }

    [Fact]
    public async Task GroupNames_AreRedacted()
    {
        var workflow = new Workflow("test")
            .WithSecret("token", "s3cret-value")
            .Step("Use $(token)", _ => { });

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--ci", "github"]));

        Assert.Contains("::group::Use ***", Lines(output));
        Assert.DoesNotContain("s3cret-value", output);
    }

    [Fact]
    public async Task NoCi_WritesNoCommands()
    {
        var workflow = new Workflow("test").Step("Lint", _ => throw new LoomTaskException("broken"));

        var output = await ConsoleCapture.CaptureAsync(async () => await workflow.RunAsync(["--ci", "none"]));

        Assert.DoesNotContain("::", output);
        Assert.DoesNotContain("##", output);
    }

    [Fact]
    public void StepGroups_CloseTheOpenGroupWhenASecondStepStarts()
    {
        var reporter = new RecordingReporter();
        var groups = new CiStepGroups(reporter);

        var first = groups.Begin("first");
        var second = groups.Begin("second");
        first.Dispose();
        second.Dispose();
        groups.Begin("third").Dispose();

        Assert.Equal(["begin first", "end", "begin third", "end"], reporter.Calls);
    }

    [Fact]
    public void StepGroups_DisposingTwiceEndsOnce()
    {
        var reporter = new RecordingReporter();
        var group = new CiStepGroups(reporter).Begin("only");

        group.Dispose();
        group.Dispose();

        Assert.Equal(["begin only", "end"], reporter.Calls);
    }

    [Fact]
    public async Task ConsoleLineLogger_WritesTimeLevelAndMessage()
    {
        var output = await ConsoleCapture.CaptureAsync(() =>
        {
            var logger = new ConsoleLineLogger(Microsoft.Extensions.Logging.LogLevel.Information);
            Microsoft.Extensions.Logging.LoggerExtensions.LogDebug(logger, "hidden");
            Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(logger, "careful {Name}", "x");
            return Task.CompletedTask;
        });

        var line = Assert.Single(Lines(output));
        Assert.Matches(@"^\d\d:\d\d:\d\d warn: careful x$", line);
    }

    [Fact]
    public async Task Azure_SetsTheBuildNumber()
    {
        bool? set = null;
        CiSystem? system = null;
        var workflow = new Workflow("test").Step("Number", context =>
        {
            system = context.Workflow.CiSystem;
            set = context.Workflow.SetCiBuildNumber("1.2.3-alpha.4 100%");
        });

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(["--ci", "azure"])));

        Assert.True(set);
        Assert.Equal(CiSystem.AzurePipelines, system);
        Assert.Contains("##vso[build.updatebuildnumber]1.2.3-alpha.4 100%AZP25", Lines(output));
    }

    [Theory]
    [InlineData("github", CiSystem.GitHubActions)]
    [InlineData("none", CiSystem.None)]
    public async Task OtherCiSystems_HaveNoBuildNumber(string ci, CiSystem expected)
    {
        bool? set = null;
        CiSystem? system = null;
        var workflow = new Workflow("test").Step("Number", context =>
        {
            system = context.Workflow.CiSystem;
            set = context.Workflow.SetCiBuildNumber("1.2.3");
        });

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(["--ci", ci])));

        Assert.False(set);
        Assert.Equal(expected, system);
        Assert.DoesNotContain("1.2.3", output);
    }

    [Fact]
    public async Task Azure_PublishesTestResults_WithTheTitleAndFilesEscaped()
    {
        bool? published = null;
        var workflow = new Workflow("test").Step("Test", context =>
        {
            published = context.Workflow.PublishCiTestResults(["/r/a.trx", "/r/b;c.trx"], "Unit tests [fast]");
        });

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(["--ci", "azure"])));

        Assert.True(published);
        Assert.Contains("##vso[results.publish type=VSTest;runTitle=Unit tests [fast%5D;publishRunAttachments=true;resultFiles=/r/a.trx,/r/b%3Bc.trx;]", Lines(output));
    }

    [Fact]
    public async Task Azure_CollectsTheSummaryInOneFile_AndUploadsItOnceWhenTheRunFinishes_EvenAfterAFailure()
    {
        var temp = Directory.CreateTempSubdirectory("loom-agent-temp-").FullName;
        Environment.SetEnvironmentVariable("AGENT_TEMPDIRECTORY", temp);
        try
        {
            var workflow = new Workflow("test")
                .Target("a", t => t.Step("One", context => Assert.True(context.Workflow.AppendCiSummary("### one\r\n"))))
                .Target("b", t => t.DependsOn("a").Step("Two", context =>
                {
                    Assert.True(context.Workflow.AppendCiSummary("### two"));
                    throw new LoomTaskException("broken");
                }));

            var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(1, await workflow.RunAsync(["--ci", "azure", "--target", "b", "--no-ci-summary"])));

            var upload = Assert.Single(Lines(output), line => line.StartsWith("##vso[task.uploadsummary]", StringComparison.Ordinal));
            var file = upload["##vso[task.uploadsummary]".Length..];
            Assert.Equal("Loom.md", Path.GetFileName(file));
            Assert.StartsWith(temp, file, StringComparison.Ordinal);
            Assert.Equal("### one\n\n### two\n\n", File.ReadAllText(file));
            Assert.True(Lines(output).IndexOf(upload) > Lines(output).FindIndex(line => line.Contains("broken")));
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENT_TEMPDIRECTORY", null);
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task Azure_WithNoSummary_UploadsNothing()
    {
        var workflow = new Workflow("test").Step("Test", _ => { });

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(["--ci", "azure"])));

        Assert.DoesNotContain("uploadsummary", output);
    }

    [Fact]
    public async Task TheSummary_HasSecretValuesRedacted()
    {
        var summary = Path.GetTempFileName();
        Environment.SetEnvironmentVariable("GITHUB_STEP_SUMMARY", summary);
        try
        {
            var workflow = new Workflow("test")
                .WithSecret("token", "s3cr3t-value")
                .Step("Test", context => context.Workflow.AppendCiSummary("The token is s3cr3t-value."));

            await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(["--ci", "github", "--no-ci-summary"])));

            var text = File.ReadAllText(summary);
            Assert.DoesNotContain("s3cr3t-value", text);
            Assert.StartsWith("The token is ", text, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUB_STEP_SUMMARY", null);
            File.Delete(summary);
        }
    }

    [Fact]
    public async Task Azure_PublishesCoverage_AndWarnsWhenASecondReportReplacesTheFirst()
    {
        var results = new List<bool>();
        var workflow = new Workflow("test").Step("Test", context =>
        {
            results.Add(context.Workflow.PublishCiCoverage("/r/a;b.xml"));
            results.Add(context.Workflow.PublishCiCoverage("/r/a;b.xml"));
            results.Add(context.Workflow.PublishCiCoverage("/r/c.xml"));
        });
        var logger = new RecordingLogger();

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(new RunArguments { Ci = CiSystem.AzurePipelines }, logger)));

        Assert.Equal([true, true, true], results);
        Assert.Equal(2, Lines(output).Count(line => line == "##vso[codecoverage.publish codecoveragetool=Cobertura;summaryfile=/r/a%3Bb.xml;]"));
        Assert.Contains("##vso[codecoverage.publish codecoveragetool=Cobertura;summaryfile=/r/c.xml;]", Lines(output));
        var warning = Assert.Single(logger.MessagesAt(LogLevel.Warning));
        Assert.Contains("'/r/c.xml' replaces '/r/a;b.xml'", warning);
    }

    [Theory]
    [InlineData("github")]
    [InlineData("none")]
    public async Task CoverageIsOnlyPublishedInAzure(string ci)
    {
        bool? published = null;
        var workflow = new Workflow("test").Step("Test", context => published = context.Workflow.PublishCiCoverage("/r/c.xml"));

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(["--ci", ci])));

        Assert.False(published);
        Assert.DoesNotContain("codecoverage", output);
    }

    [Fact]
    public async Task GitHub_AppendsToTheJobSummary_AndHasNoTestsTab()
    {
        var summary = Path.GetTempFileName();
        Environment.SetEnvironmentVariable("GITHUB_STEP_SUMMARY", summary);
        try
        {
            bool? published = null;
            var workflow = new Workflow("test").Step("Test", context =>
            {
                published = context.Workflow.PublishCiTestResults(["/r/a.trx"], "Unit tests");
                Assert.True(context.Workflow.AppendCiSummary("### one\r\n"));
                Assert.True(context.Workflow.AppendCiSummary("### two"));
            });

            await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(["--ci", "github", "--no-ci-summary"])));

            Assert.False(published);
            Assert.Equal("### one\n\n### two\n\n", File.ReadAllText(summary));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GITHUB_STEP_SUMMARY", null);
            File.Delete(summary);
        }
    }

    [Fact]
    public async Task NoCi_PublishesNothing()
    {
        var workflow = new Workflow("test").Step("Test", context =>
        {
            Assert.False(context.Workflow.PublishCiTestResults(["/r/a.trx"], "Unit tests"));
            Assert.False(context.Workflow.AppendCiSummary("### hi"));
        });

        var output = await ConsoleCapture.CaptureAsync(async () => Assert.Equal(0, await workflow.RunAsync(["--ci", "none"])));

        Assert.DoesNotContain("results.publish", output);
    }

    private static List<string> Lines(string output) =>
        output.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries).ToList();

    private sealed class RecordingReporter : CiReporter
    {
        public List<string> Calls { get; } = [];

        public override CiSystem System => CiSystem.None;

        public override void Error(string message) => Calls.Add($"error {message}");

        public override void Warning(string message) => Calls.Add($"warning {message}");

        public override void BeginGroup(string name) => Calls.Add($"begin {name}");

        public override void EndGroup() => Calls.Add("end");

        public override bool SetOutput(string name, string value, bool secret)
        {
            Calls.Add($"output {name}");
            return true;
        }
    }
}
