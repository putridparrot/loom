namespace Loom.Core.Tests;

/// <summary><c>.Matrix(...)</c> and JSON <c>"matrix"</c>: one target per combination of the axes' values, and one that runs them all.</summary>
public sealed class MatrixTests
{
    private static async Task<(int ExitCode, string Output, CapturingLogger Logger)> RunAsync(Workflow workflow, params string[] args)
    {
        var logger = new CapturingLogger();
        var exitCode = 0;
        var output = await ConsoleCapture.CaptureAsync(async () => exitCode = await workflow.RunAsync(RunArguments.Parse(args), logger));
        return (exitCode, output, logger);
    }

    private static Workflow TestMatrix(List<string> ran, Action<MatrixBuilder>? more = null) =>
        new Workflow("test").Matrix(
            "test",
            m =>
            {
                m.Axis("framework", "net8.0", "net10.0").Axis("os", "linux", "windows");
                more?.Invoke(m);
            },
            (t, cell) => t.Step($"test {cell["framework"]} on {cell["os"]}", _ =>
            {
                lock (ran)
                {
                    ran.Add($"{cell["framework"]}/{cell["os"]}");
                }
            }));

    [Fact]
    public void EachCombination_IsATarget_NamedAfterItsValues_FirstAxisSlowest()
    {
        var workflow = TestMatrix([]);

        Assert.Equal(
            ["test-net8.0-linux", "test-net8.0-windows", "test-net10.0-linux", "test-net10.0-windows", "test"],
            workflow.Targets.Keys);
    }

    [Fact]
    public void TheMatrixTarget_DependsOnEveryCombination_AndHasNoStepsOfItsOwn()
    {
        var test = TestMatrix([]).Targets["test"];

        Assert.Equal(["test-net8.0-linux", "test-net8.0-windows", "test-net10.0-linux", "test-net10.0-windows"], test.Dependencies);
        Assert.Empty(test.Steps);
        Assert.Equal("Every combination of test (4)", test.DescriptionText);
    }

    [Fact]
    public void ACombination_IsDescribedByItsValues_UnlessItSaysOtherwise()
    {
        var workflow = new Workflow("test").Matrix(
            "test",
            m => m.Axis("framework", "net8.0", "net10.0"),
            (t, cell) =>
            {
                if (cell["framework"] == "net10.0")
                {
                    t.Description("The new one");
                }
            });

        Assert.Equal("test with framework=net8.0", workflow.Targets["test-net8.0"].DescriptionText);
        Assert.Equal("The new one", workflow.Targets["test-net10.0"].DescriptionText);
    }

    [Fact]
    public async Task RunningTheMatrix_RunsEveryCombination()
    {
        List<string> ran = [];

        var (exitCode, _, _) = await RunAsync(TestMatrix(ran), "--target", "test");

        Assert.Equal(0, exitCode);
        Assert.Equal(["net10.0/linux", "net10.0/windows", "net8.0/linux", "net8.0/windows"], ran.Order());
    }

    [Fact]
    public async Task ACombination_RunsOnItsOwn()
    {
        List<string> ran = [];

        var (exitCode, _, _) = await RunAsync(TestMatrix(ran), "--target", "test-net10.0-windows");

        Assert.Equal(0, exitCode);
        Assert.Equal(["net10.0/windows"], ran);
    }

    [Fact]
    public async Task TheCombinations_RunAtTheSameTime()
    {
        var waiting = 0;
        var allThere = new TaskCompletionSource();
        var workflow = new Workflow("test").Matrix(
            "test",
            m => m.Axis("n", "1", "2", "3"),
            (t, _) => t.Step("wait for the others", async (_, cancellationToken) =>
            {
                if (Interlocked.Increment(ref waiting) == 3)
                {
                    allThere.TrySetResult();
                }

                await allThere.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }));

        var (exitCode, _, _) = await RunAsync(workflow, "--target", "test");

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public void Exclude_LeavesCombinationsOut()
    {
        var workflow = TestMatrix([], m => m.Exclude(cell => cell["os"] == "windows" && cell["framework"] == "net8.0"));

        Assert.Equal(["test-net8.0-linux", "test-net10.0-linux", "test-net10.0-windows", "test"], workflow.Targets.Keys);
        Assert.Equal(["test-net8.0-linux", "test-net10.0-linux", "test-net10.0-windows"], workflow.Targets["test"].Dependencies);
    }

    [Fact]
    public void ACell_IsLookedUpIgnoringCase_AndNamesItsAxesWhenAskedForAnother()
    {
        MatrixCell? seen = null;
        new Workflow("test").Matrix("m", m => m.Axis("Framework", "net8.0"), (_, cell) => seen = cell);

        Assert.Equal("net8.0", seen!["framework"]);
        Assert.Equal("Framework=net8.0", seen.ToString());
        Assert.Contains("its axes are Framework", Assert.Throws<KeyNotFoundException>(() => seen["os"]).Message);
    }

    [Fact]
    public async Task OtherTargets_CanDependOnTheMatrix_OrOneCombination()
    {
        List<string> ran = [];
        var workflow = TestMatrix(ran)
            .Target("ci", t => t.DependsOn("test").Step("ci", _ => ran.Add("ci")))
            .Target("quick", t => t.DependsOn("test-net10.0-linux").Step("quick", _ => ran.Add("quick")));

        await RunAsync(workflow, "--target", "ci");
        Assert.Equal(5, ran.Count);
        Assert.Equal("ci", ran[^1]);

        ran.Clear();
        await RunAsync(workflow, "--target", "quick");
        Assert.Equal(["net10.0/linux", "quick"], ran);
    }

    [Fact]
    public async Task List_ShowsEveryCombination()
    {
        var (exitCode, output, _) = await RunAsync(TestMatrix([]), "--list");

        Assert.Equal(0, exitCode);
        Assert.Contains("test-net8.0-linux", output);
        Assert.Contains("test with framework=net8.0, os=linux", output);
        Assert.Contains("Every combination of test (4)", output);
    }

    [Theory]
    [InlineData("", "needs a name of letters")]
    [InlineData("two words", "needs a name of letters")]
    [InlineData("1st", "needs a name of letters")]
    public void AnAxis_NeedsAName(string name, string expected) =>
        Assert.Contains(expected, Assert.Throws<LoomException>(() => new MatrixBuilder().Axis(name, "x")).Message);

    [Fact]
    public void AnAxis_NeedsValues_EachUsableInAName_AndEachOnce()
    {
        Assert.Contains("needs at least one value", Assert.Throws<LoomException>(() => new MatrixBuilder().Axis("os")).Message);
        Assert.Contains("can't be empty or hold spaces", Assert.Throws<LoomException>(() => new MatrixBuilder().Axis("os", "linux", "")).Message);
        Assert.Contains("can't be empty or hold spaces", Assert.Throws<LoomException>(() => new MatrixBuilder().Axis("os", "mac os")).Message);
        Assert.Contains("'Linux' twice", Assert.Throws<LoomException>(() => new MatrixBuilder().Axis("os", "Linux", "linux")).Message);
        Assert.Contains("given twice", Assert.Throws<LoomException>(() => new MatrixBuilder().Axis("os", "linux").Axis("OS", "windows")).Message);
    }

    [Fact]
    public void AMatrix_NeedsAnAxis_AndACombinationLeft()
    {
        Assert.Contains(
            "Matrix 'test' needs at least one axis",
            Assert.Throws<LoomException>(() => new Workflow("w").Matrix("test", _ => { }, (_, _) => { })).Message);
        Assert.Contains(
            "excludes every combination",
            Assert.Throws<LoomException>(() => new Workflow("w").Matrix("test", m => m.Axis("os", "linux").Exclude(_ => true), (_, _) => { })).Message);
    }

    [Fact]
    public void ACombination_CantTakeANameAlreadyUsed()
    {
        var workflow = new Workflow("w").Target("test-linux", t => t.Step("x", _ => { }));

        Assert.Contains(
            "'test-linux' is already defined",
            Assert.Throws<LoomException>(() => workflow.Matrix("test", m => m.Axis("os", "linux"), (_, _) => { })).Message);
    }

    // ---- JSON ----

    private static Workflow LoadJson(string json, ITask? task = null)
    {
        var directory = Directory.CreateTempSubdirectory("loom-matrix-").FullName;
        try
        {
            var path = Path.Combine(directory, "build.loom.json");
            File.WriteAllText(path, json);
            return Workflow.FromProject(LoomProjectLoader.Load(path), new TaskRegistry([task ?? new RecordingTask("record")]));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private const string JsonMatrix = """
        {
          "variables": { "version": "1.0" },
          "targets": {
            "build-net8.0": { "steps": [ { "task": "record" } ] },
            "build-net10.0": { "steps": [ { "task": "record" } ] },
            "test": {
              "description": "Test $(matrix.framework) on $(matrix.os)",
              "matrix": {
                "framework": [ "net8.0", "net10.0" ],
                "os": [ "linux", "windows" ],
                "exclude": [ { "framework": "NET8.0", "os": "windows" } ]
              },
              "dependsOn": [ "build-$(matrix.framework)" ],
              "steps": [
                {
                  "task": "record",
                  "displayName": "test $(matrix.framework)",
                  "inputs": { "framework": "$(matrix.framework)", "os": "$(MATRIX.OS)", "version": "$(version)", "args": [ "--framework", "$(matrix.framework)" ] }
                }
              ],
              "finally": [ { "task": "record", "displayName": "clean up $(matrix.os)" } ]
            }
          }
        }
        """;

    [Fact]
    public void Json_AMatrix_MakesATargetPerCombination_LessTheExcluded()
    {
        var workflow = LoadJson(JsonMatrix);

        Assert.Equal(["test-net8.0-linux", "test-net10.0-linux", "test-net10.0-windows"], workflow.Targets["test"].Dependencies);
        Assert.Equal("Every combination of test (3)", workflow.Targets["test"].DescriptionText);
        Assert.False(workflow.Targets.ContainsKey("test-net8.0-windows"));
    }

    [Fact]
    public void Json_PutsEachCombinationsValuesIn()
    {
        var target = LoadJson(JsonMatrix).Targets["test-net10.0-windows"];

        Assert.Equal("Test net10.0 on windows", target.DescriptionText);
        Assert.Equal(["build-net10.0"], target.Dependencies);
        var step = Assert.Single(target.Steps);
        Assert.Equal("test net10.0", step.DisplayName);
        Assert.Equal("net10.0", step.Inputs["framework"]);
        Assert.Equal("windows", step.Inputs["os"]);
        Assert.Equal("$(version)", step.Inputs["version"]);
        Assert.Equal(["--framework", "net10.0"], step.ListInputs!["args"]);
        Assert.Equal("clean up windows", Assert.Single(target.FinallySteps).DisplayName);
    }

    [Fact]
    public async Task Json_RunningTheMatrix_RunsEachCombinationAfterItsOwnBuild()
    {
        var task = new RecordingTask("record");
        var workflow = LoadJson(JsonMatrix, task);

        var (exitCode, _, _) = await RunAsync(workflow, "--target", "test-net8.0-linux");

        Assert.Equal(0, exitCode);
        Assert.Equal(["record", "test net8.0", "clean up linux"], task.Invocations.Select(invocation => invocation.DisplayName));
        Assert.Equal("linux", task.Invocations[1].Inputs["os"]);
    }

    [Fact]
    public void Json_ConfirmWhenAndIncremental_GetTheValuesToo()
    {
        var workflow = LoadJson("""
            {
              "targets": {
                "deploy": {
                  "matrix": { "region": [ "uksouth", "westeurope" ] },
                  "confirm": "Deploy to $(matrix.region)?",
                  "when": { "region": { "notEquals": "$(matrix.region)" } },
                  "requires": [ "key-$(matrix.region)" ],
                  "exclusive": [ "slot-$(matrix.region)" ],
                  "incremental": { "inputs": [ "src/$(matrix.region)/**" ], "outputs": [ "out/$(matrix.region).zip" ] },
                  "steps": [ { "task": "record" } ]
                }
              }
            }
            """);

        var target = workflow.Targets["deploy-westeurope"];
        Assert.Equal("Deploy to westeurope?", target.ConfirmationMessage);
        Assert.Equal(["key-westeurope"], target.RequiredParameters);
        Assert.Equal(["slot-westeurope"], target.ExclusiveResources);
        Assert.Equal(["src/westeurope/**"], target.IncrementalSpec!.Inputs);
        Assert.Equal(["out/westeurope.zip"], target.IncrementalSpec.Outputs);

        var context = new WorkflowContext { WorkingDirectory = ".", Logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance };
        context.Variables["region"] = "westeurope";
        Assert.False(target.Condition!(context));
        Assert.True(workflow.Targets["deploy-uksouth"].Condition!(context));
    }

    [Theory]
    [InlineData("""{ "framework": "net8.0" }""", "matrix axis 'framework' must be a list of values")]
    [InlineData("""{ "framework": [ 8 ] }""", "matrix axis 'framework' must be a list of values")]
    [InlineData("""{ "framework": [] }""", "needs at least one value")]
    [InlineData("""{ }""", "needs at least one axis")]
    [InlineData("""{ "framework": [ "net8.0" ], "exclude": { "framework": "net8.0" } }""", "'exclude' must be a list of combinations")]
    [InlineData("""{ "framework": [ "net8.0" ], "exclude": [ { } ] }""", "'exclude' must be a list of combinations")]
    [InlineData("""{ "framework": [ "net8.0" ], "exclude": [ { "framework": 8 } ] }""", "'exclude' must be a list of combinations")]
    [InlineData("""{ "framework": [ "net8.0" ], "exclude": [ { "os": "linux" } ] }""", "names 'os', which isn't one of its axes (framework)")]
    [InlineData("""{ "framework": [ "net8.0" ], "exclude": [ { "framework": "net8.0" } ] }""", "excludes every combination")]
    public void Json_ABadMatrix_IsRejected(string matrix, string expected)
    {
        var json = $$"""{ "targets": { "test": { "matrix": {{matrix}}, "steps": [ { "task": "record" } ] } } }""";

        Assert.Contains(expected, Assert.Throws<LoomException>(() => LoadJson(json)).Message);
    }

    [Fact]
    public void Json_AnUnknownAxis_IsAnError()
    {
        var json = """{ "targets": { "test": { "matrix": { "os": [ "linux" ] }, "steps": [ { "task": "record", "inputs": { "f": "$(matrix.framework)" } } ] } } }""";

        Assert.Contains(
            "Target 'test' uses $(matrix.framework), but its matrix has no axis 'framework' (it has os)",
            Assert.Throws<LoomException>(() => LoadJson(json)).Message);
    }

    [Fact]
    public void Json_MatrixValues_OutsideAMatrix_AreAnError()
    {
        var json = """{ "targets": { "test": { "dependsOn": [ "build-$(matrix.os)" ], "steps": [ { "task": "record" } ] } } }""";

        Assert.Contains(
            "Target 'test' uses $(matrix.os), but it has no 'matrix'",
            Assert.Throws<LoomException>(() => LoadJson(json)).Message);
    }
}
