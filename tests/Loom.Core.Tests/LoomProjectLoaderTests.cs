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

    [Fact]
    public void Load_ThrowsWhenTheFileIsMissing() =>
        Assert.Throws<LoomException>(() => LoomProjectLoader.Load(_path + ".missing"));

    private LoomProject Load(string json)
    {
        File.WriteAllText(_path, json);
        return LoomProjectLoader.Load(_path);
    }
}
