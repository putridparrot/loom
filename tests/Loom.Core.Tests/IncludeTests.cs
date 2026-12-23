namespace Loom.Core.Tests;

/// <summary><c>"include"</c> in a JSON project: taking in another file's variables, secrets, parameters and targets.</summary>
public sealed class IncludeTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("loom-include-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string Write(string relativePath, string json)
    {
        var path = Path.Combine(_directory, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        return path;
    }

    private LoomProject Load(string json) => LoomProjectLoader.Load(Write("build.loom.json", json));

    private string LoadFails(string json) => Assert.Throws<LoomException>(() => Load(json)).Message;

    private const string DotNet = """
        {
          "variables": { "configuration": "Release", "solution": "App.slnx" },
          "secrets": [ "nuget_api_key" ],
          "parameters": { "nuget_api_key": { "fromEnvironment": "NUGET_API_KEY", "secret": true } },
          "targets": {
            "build": { "steps": [ { "task": "record" } ] },
            "test": { "dependsOn": [ "build" ], "steps": [ { "task": "record" } ] }
          }
        }
        """;

    [Fact]
    public void AnIncludedFile_ItsTargetsVariablesSecretsAndParameters_AreTakenIn()
    {
        Write("shared/dotnet.loom.json", DotNet);

        var project = Load("""
            {
              "include": [ "shared/dotnet.loom.json" ],
              "targets": { "all": { "dependsOn": [ "test" ] } }
            }
            """);

        Assert.Equal(["build", "test", "all"], project.Targets.Keys);
        Assert.Equal("Release", project.Variables["configuration"]);
        Assert.Equal(["nuget_api_key"], project.Secrets);
        Assert.Equal("NUGET_API_KEY", project.Parameters["nuget_api_key"].FromEnvironment);
        Assert.Empty(project.Include);
    }

    [Fact]
    public void TheIncludingFile_WinsOverWhatItIncludes_AndALaterIncludeOverAnEarlierOne()
    {
        Write("a.loom.json", """{ "variables": { "configuration": "Debug", "verbosity": "quiet", "from": "a" }, "parameters": { "p": { "default": "a" } } }""");
        Write("b.loom.json", """{ "variables": { "verbosity": "normal", "from": "b" }, "parameters": { "p": { "default": "b" } } }""");

        var project = Load("""
            {
              "include": [ "a.loom.json", "b.loom.json" ],
              "variables": { "from": "main" },
              "parameters": { "p": { "default": "main" } },
              "steps": [ { "task": "record" } ]
            }
            """);

        Assert.Equal("Debug", project.Variables["configuration"]);
        Assert.Equal("normal", project.Variables["verbosity"]);
        Assert.Equal("main", project.Variables["from"]);
        Assert.Equal("main", project.Parameters["p"].Default);
    }

    [Fact]
    public void Includes_Nest_RelativeToTheFileThatIncludesThem()
    {
        Write("shared/dotnet.loom.json", DotNet);
        Write("shared/release.loom.json", """
            {
              "include": [ "dotnet.loom.json" ],
              "targets": { "pack": { "dependsOn": [ "test" ], "steps": [ { "task": "record" } ] } }
            }
            """);

        var project = Load("""{ "include": [ "shared/release.loom.json" ] }""");

        Assert.Equal(["build", "test", "pack"], project.Targets.Keys);
    }

    [Fact]
    public void AFileReachedTwice_IsTakenInOnce()
    {
        Write("common.loom.json", """{ "targets": { "restore": { "steps": [ { "task": "record" } ] } } }""");
        Write("a.loom.json", """{ "include": [ "common.loom.json" ], "targets": { "a": { "dependsOn": [ "restore" ] } } }""");
        Write("b.loom.json", """{ "include": [ "./common.loom.json" ], "targets": { "b": { "dependsOn": [ "restore" ] } } }""");

        var project = Load("""{ "include": [ "a.loom.json", "b.loom.json" ] }""");

        Assert.Equal(["restore", "a", "b"], project.Targets.Keys);
    }

    [Fact]
    public void ATargetDefinedTwice_IsAnError_NamingBothFiles()
    {
        Write("shared/dotnet.loom.json", DotNet);

        var message = LoadFails("""
            {
              "include": [ "shared/dotnet.loom.json" ],
              "targets": { "TEST": { "steps": [ { "task": "record" } ] } }
            }
            """);

        Assert.Contains("Target 'TEST' is defined in both", message);
        Assert.Contains("dotnet.loom.json", message);
        Assert.Contains("build.loom.json", message);
    }

    [Fact]
    public void ATargetInTwoIncludedFiles_IsAnError()
    {
        Write("a.loom.json", """{ "targets": { "build": { "steps": [ { "task": "record" } ] } } }""");
        Write("b.loom.json", """{ "targets": { "build": { "steps": [ { "task": "record" } ] } } }""");

        var message = LoadFails("""{ "include": [ "a.loom.json", "b.loom.json" ] }""");

        Assert.Contains("Target 'build' is defined in both", message);
        Assert.Contains("a.loom.json", message);
        Assert.Contains("b.loom.json", message);
    }

    [Fact]
    public void ACycle_IsAnError_ShowingTheWayRound()
    {
        Write("a.loom.json", """{ "include": [ "b.loom.json" ] }""");
        Write("b.loom.json", """{ "include": [ "a.loom.json" ] }""");

        var message = LoadFails("""{ "include": [ "a.loom.json" ], "steps": [ { "task": "record" } ] }""");

        Assert.Contains("includes 'a.loom.json', which leads back to itself: a.loom.json -> b.loom.json -> a.loom.json", message);
    }

    [Fact]
    public void IncludingItself_IsAnError() =>
        Assert.Contains("leads back to itself: build.loom.json -> build.loom.json", LoadFails("""{ "include": [ "build.loom.json" ], "steps": [ { "task": "record" } ] }"""));

    [Fact]
    public void AMissingFile_IsAnError_NamingWhatIncludedIt()
    {
        var message = LoadFails("""{ "include": [ "shared/nope.loom.json" ], "steps": [ { "task": "record" } ] }""");

        Assert.Contains("build.loom.json' includes 'shared/nope.loom.json', which isn't there", message);
    }

    [Fact]
    public void AnEmptyEntry_IsAnError() =>
        Assert.Contains("has an empty 'include' entry", LoadFails("""{ "include": [ " " ], "steps": [ { "task": "record" } ] }"""));

    [Theory]
    [InlineData("""{ "steps": [ { "task": "record" } ] }""", "sets steps,")]
    [InlineData("""{ "name": "shared", "defaultTarget": "build" }""", "sets name, defaultTarget,")]
    [InlineData("""{ "finally": [], "maxParallel": 2, "userSecretsId": "x", "ciSummary": false, "groupOutput": true, "continueOnError": true, "exportToCi": [] }""",
        "sets finally, maxParallel, userSecretsId, ciSummary, groupOutput, continueOnError, exportToCi,")]
    public void AnIncludedFile_CantSetWhatOnlyTheMainFileCan(string included, string expected)
    {
        Write("shared.loom.json", included);

        var message = LoadFails("""{ "include": [ "shared.loom.json" ], "steps": [ { "task": "record" } ] }""");

        Assert.Contains($"Included file '{Path.Combine(_directory, "shared.loom.json")}' {expected} which only the main project file can", message);
    }

    [Fact]
    public void AnIncludedFile_IsCheckedLikeTheMainOne()
    {
        Write("shared.loom.json", """{ "targets": { "a": { "summary": "x" } } }""");

        var message = LoadFails("""{ "include": [ "shared.loom.json" ] }""");

        Assert.Contains("Included file", message);
        Assert.Contains("target 'a' has unknown properties: summary", message);
    }

    [Fact]
    public void AnIncludedFile_ThatIsntJson_SaysWhichFile()
    {
        Write("shared.loom.json", "{ not json");

        Assert.Contains("shared.loom.json' is not valid JSON", LoadFails("""{ "include": [ "shared.loom.json" ] }"""));
    }

    [Fact]
    public void AProjectWithNothingToRun_EvenAfterIncluding_IsAnError()
    {
        Write("vars.loom.json", """{ "variables": { "a": "1" } }""");

        Assert.Contains("defines no steps or targets", LoadFails("""{ "include": [ "vars.loom.json" ] }"""));
    }

    [Fact]
    public void AnIncludedFile_CanHoldJustVariables()
    {
        Write("vars.loom.json", """{ "variables": { "a": "1" } }""");

        Assert.Equal("1", Load("""{ "include": [ "vars.loom.json" ], "steps": [ { "task": "record" } ] }""").Variables["a"]);
    }

    [Fact]
    public async Task AnIncludedTarget_RunsLikeAnyOther()
    {
        Write("shared/dotnet.loom.json", DotNet);
        var task = new RecordingTask("record");
        var project = Load("""
            {
              "include": [ "shared/dotnet.loom.json" ],
              "targets": {
                "all": { "dependsOn": [ "test" ], "steps": [ { "task": "record", "displayName": "all in $(configuration)" } ] }
              }
            }
            """);
        var workflow = Workflow.FromProject(project, new TaskRegistry([task]));

        var exitCode = 0;
        await ConsoleCapture.CaptureAsync(async () => exitCode = await workflow.RunAsync(RunArguments.Parse(["--target", "all", "--set", "nuget_api_key=x"]), new CapturingLogger()));

        Assert.Equal(0, exitCode);
        Assert.Equal(["record", "record", "all in Release"], task.Invocations.Select(invocation => invocation.DisplayName));
    }
}
