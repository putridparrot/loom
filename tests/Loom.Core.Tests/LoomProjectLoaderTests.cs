namespace Loom.Core.Tests;

public sealed class LoomProjectLoaderTests : IDisposable
{
    private readonly string _path = Path.GetTempFileName();

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void Load_ReadsAProjectWithCommentsAndTrailingCommas()
    {
        var project = Load("""
            {
              // a comment
              "name": "Demo",
              "variables": { "environment": "dev" },
              "secrets": ["password"],
              "steps": [
                { "task": "exec", "displayName": "Run", "inputs": { "command": "dotnet" }, "retries": 2, "timeoutSeconds": 5 },
              ],
            }
            """);

        Assert.Equal("Demo", project.Name);
        Assert.Equal("dev", project.Variables["environment"]);
        Assert.Equal(["password"], project.Secrets);
        var step = Assert.Single(project.Steps);
        Assert.Equal("exec", step.Task);
        Assert.Equal("dotnet", step.Inputs["command"]);
        Assert.Equal(2, step.Retries);
        Assert.Equal(5, step.TimeoutSeconds);
    }

    [Theory]
    [InlineData("{ not json", "not valid JSON")]
    [InlineData("null", "is empty")]
    [InlineData("""{ "steps": [] }""", "defines no steps")]
    [InlineData("""{ "steps": [ { "displayName": "no task" } ] }""", "not valid JSON")]
    public void Load_ThrowsALoomExceptionForABadProject(string json, string expected) =>
        Assert.Contains(expected, Assert.Throws<LoomException>(() => Load(json)).Message);

    [Theory]
    [InlineData("""{ "secret": ["x"], "steps": [ { "task": "exec" } ] }""", "unknown properties: secret.")]
    [InlineData("""{ "stpes": [ { "task": "exec" } ] }""", "unknown properties: stpes.")]
    [InlineData("""{ "steps": [ { "task": "exec", "displayName": "Run", "retires": 2, "timeout": 5 } ] }""", "step 'Run' has unknown properties: retires, timeout.")]
    public void Load_RejectsUnknownProperties(string json, string expected) =>
        Assert.Contains(expected, Assert.Throws<LoomException>(() => Load(json)).Message);

    [Fact]
    public void Load_ReadsArraysAsListInputsAndScalarsAsText()
    {
        var step = Assert.Single(Load("""
            { "steps": [ { "task": "x", "inputs": { "Tag": ["a", "$(v)"], "depth": 1, "noCache": false, "name": "n" } } ] }
            """).Steps);

        Assert.Equal(["a", "$(v)"], step.ListInputs["tag"]);
        Assert.Equal("1", step.Inputs["depth"]);
        Assert.Equal("false", step.Inputs["noCache"]);
        Assert.Equal("n", step.Inputs["NAME"]);
        Assert.False(step.Inputs.ContainsKey("tag"));
    }

    [Theory]
    [InlineData("""{ "a": { "b": 1 } }""", "input 'a' must be a string")]
    [InlineData("""{ "a": null }""", "input 'a' must be a string")]
    [InlineData("""{ "a": [["b"]] }""", "input 'a' can only list")]
    [InlineData("""{ "a": "x", "A": "y" }""", "sets input 'A' more than once")]
    public void Load_RejectsInputsItCannotUse(string inputs, string expected) =>
        Assert.Contains(expected, Assert.Throws<LoomException>(() => Load($$"""{ "steps": [ { "task": "x", "inputs": {{inputs}} } ] }""")).Message);

    [Fact]
    public void Load_ReadsTargets()
    {
        var project = Load("""
            {
              "defaultTarget": "all",
              "continueOnError": true,
              "steps": [ { "task": "x" } ],
              "targets": {
                "build": { "steps": [ { "task": "exec", "inputs": { "arguments": ["a"] } } ] },
                "docker": { "dependsOn": ["build"], "parallel": true, "when": { "build_reason": { "notEquals": "PullRequest" } } },
                "all": { "dependsOn": ["build", "docker"] }
              }
            }
            """);

        Assert.Equal("all", project.DefaultTarget);
        Assert.True(project.ContinueOnError);
        Assert.Equal(["a"], project.Targets["build"].Steps[0].ListInputs["arguments"]);
        var docker = project.Targets["docker"];
        Assert.Equal(["build"], docker.DependsOn);
        Assert.True(docker.Parallel);
        Assert.Equal("PullRequest", docker.When!["build_reason"].NotEqualTo);
        Assert.Null(docker.When["build_reason"].EqualTo);
    }

    [Theory]
    [InlineData("""{ "targets": { "a": { "dependOn": ["b"] } } }""", "target 'a' has unknown properties: dependOn.")]
    [InlineData("""{ "targets": { "a": { "steps": [ { "task": "x", "retry": 1 } ] } } }""", "target 'a': step 'x' has unknown properties: retry.")]
    [InlineData("""{ "targets": { "a": { "when": { "v": { "equal": "x" } } } } }""", "condition on 'v' has unknown properties: equal.")]
    [InlineData("""{ "targets": { "a": { "when": { "v": { } } } } }""", "exactly one of 'equals' and 'notEquals'")]
    [InlineData("""{ "targets": { "a": { "when": { "v": { "equals": "x", "notEquals": "y" } } } } }""", "exactly one of 'equals' and 'notEquals'")]
    [InlineData("""{ "steps": [ { "task": "x", "timeoutSeconds": 0 } ] }""", "must be more than 0")]
    [InlineData("""{ "name": "n" }""", "defines no steps or targets")]
    [InlineData("""{ "finally": [ { "task": "x" } ] }""", "defines no steps or targets")]
    [InlineData("""{ "steps": [ { "task": "x" } ], "maxParallel": 0 }""", "maxParallel 0; it must be at least 1")]
    [InlineData("""{ "steps": [ { "task": "x" } ], "finally": [ { "task": "y", "retry": 1 } ] }""", "finally: step 'y' has unknown properties: retry.")]
    [InlineData("""{ "targets": { "a": { "steps": [], "finally": [ { "task": "y", "timeoutSeconds": -1 } ] } } }""", "target 'a': finally: step 'y' has timeoutSeconds -1")]
    [InlineData("""{ "steps": [ { "task": "x" } ], "parameters": { "v": { "required": true } } }""", "parameter 'v' has unknown properties: required.")]
    [InlineData("""{ "targets": { "a": { "summary": "x" } } }""", "Valid properties: description, dependsOn, parallel, when, requires, exclusive, paths, project, confirm, matrix, incremental, steps, finally.")]
    public void Load_RejectsABadTarget(string json, string expected) =>
        Assert.Contains(expected, Assert.Throws<LoomException>(() => Load(json)).Message);

    [Fact]
    public void Load_AllowsASchemaReferenceAndAnyPropertyCasing() =>
        Assert.Equal(2, Load("""{ "$schema": "loom.schema.json", "Steps": [ { "Task": "exec", "RETRIES": 2 } ] }""").Steps[0].Retries);

    [Fact]
    public void Load_ReadsParametersFinallyStepsAndDescriptions()
    {
        var project = Load("""
            {
              "parameters": {
                "version": { "description": "The package version" },
                "apiKey": { "fromEnvironment": "NUGET_API_KEY", "secret": true, "default": "none" }
              },
              "targets": {
                "test": {
                  "description": "Run the tests",
                  "steps": [ { "task": "exec", "inputs": { "command": "dotnet" } } ],
                  "finally": [ { "task": "exec", "inputs": { "command": "docker", "arguments": ["stop", "db"] } } ]
                }
              },
              "finally": [ { "task": "delete-files", "inputs": { "files": "*.tmp" } } ]
            }
            """);

        Assert.Equal("The package version", project.Parameters["version"].Description);
        Assert.Equal("NUGET_API_KEY", project.Parameters["apiKey"].FromEnvironment);
        Assert.True(project.Parameters["apiKey"].Secret);
        Assert.Equal("none", project.Parameters["apiKey"].Default);
        Assert.Equal("Run the tests", project.Targets["test"].Description);
        Assert.Equal(["stop", "db"], Assert.Single(project.Targets["test"].Finally).ListInputs["arguments"]);
        Assert.Equal("*.tmp", Assert.Single(project.Finally).Inputs["files"]);
    }

    [Fact]
    public void Load_ReadsUserSecretsId()
    {
        var project = Load("""
            {
              "userSecretsId": "loom-sample",
              "steps": [ { "task": "exec", "inputs": { "command": "dotnet" } } ]
            }
            """);

        Assert.Equal("loom-sample", project.UserSecretsId);
    }

    [Fact]
    public void Load_ThrowsWhenTheFileIsMissing() =>
        Assert.Throws<LoomException>(() => LoomProjectLoader.Load(_path + ".missing"));

    private LoomProject Load(string json)
    {
        File.WriteAllText(_path, json);
        return LoomProjectLoader.Load(_path);
    }
}
