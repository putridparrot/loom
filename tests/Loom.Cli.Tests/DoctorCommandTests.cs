using Loom.Core;

namespace Loom.Cli.Tests;

public sealed class DoctorCommandTests
{
    [Theory]
    [InlineData("#:package LoomRunner.Core@0.13.0", "0.13.0")]
    [InlineData("#:package  LoomRunner.Tasks.Git@0.9.1-beta.1", "0.9.1-beta.1")]
    [InlineData("#:package LoomRunner.Core@0.14.0", null)]
    [InlineData("#:package LoomRunner.Core@0.*", null)]
    [InlineData("#:package Serilog@0.1.0", null)]
    [InlineData("// #:package LoomRunner.Core@0.13.0", null)]
    public void TooOld_IsAVersionWithoutDoctor(string line, string? expected) =>
        Assert.Equal(expected, DoctorCommand.TooOld(["using Loom.Core;", line]));

    [Fact]
    public async Task AProjectFile_IsRunWithDoctor_AndTheOptionsGiven()
    {
        string[]? ran = null;
        var command = new DoctorCommand(args =>
        {
            ran = args;
            return Task.FromResult(1);
        });

        Assert.Equal(1, await command.ExecuteAsync(["x.loom.json", "--target", "deploy", "--json"]));
        Assert.Equal(["x.loom.json", "--doctor", "--target", "deploy", "--json"], ran!);
    }

    [Fact]
    public async Task AMissingCSharpWorkflow_IsAnError() =>
        Assert.Contains("not found", (await Assert.ThrowsAsync<LoomException>(() => new DoctorCommand(_ => Task.FromResult(0)).ExecuteAsync(["none.loom.cs"]))).Message);

    /// <summary>The tasks whose names say what they run; a new one that forgets to say so fails here.</summary>
    [Fact]
    public void BuiltInTasks_SayWhichProgramsTheyRun()
    {
        var inputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["command"] = "helm" };
        foreach (var task in BuiltInTasks.All())
        {
            string[] expected = task.Name switch
            {
                "exec" => ["helm"],
                "acr-login" => ["az", "docker"],
                "changelog-update" or "commit-message" => ["git"],
                "nuget-push" => ["dotnet"],
                var name when name.StartsWith("docker-") => ["docker"],
                var name when name.StartsWith("dotnet-") => ["dotnet"],
                var name when name.StartsWith("git-") => ["git"],
                var name when name.StartsWith("acr-") || name.StartsWith("azure-") => ["az"],
                _ => [],
            };
            Assert.Equal((task.Name, string.Join(",", expected)), (task.Name, string.Join(",", (task as IRunsPrograms)?.ProgramsRun(inputs) ?? [])));
        }
    }
}
