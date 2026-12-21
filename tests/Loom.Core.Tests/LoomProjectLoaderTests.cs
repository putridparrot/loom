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
    public void Load_AllowsASchemaReferenceAndAnyPropertyCasing() =>
        Assert.Equal(2, Load("""{ "$schema": "loom.schema.json", "Steps": [ { "Task": "exec", "RETRIES": 2 } ] }""").Steps[0].Retries);

    [Fact]
    public void Load_ThrowsWhenTheFileIsMissing() =>
        Assert.Throws<LoomException>(() => LoomProjectLoader.Load(_path + ".missing"));

    private LoomProject Load(string json)
    {
        File.WriteAllText(_path, json);
        return LoomProjectLoader.Load(_path);
    }
}
