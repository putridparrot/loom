using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Loom.Cli.Tests;

/// <summary>The "dotnet new loom" template in templates/Loom.Templates.</summary>
public partial class TemplateTests
{
    private static readonly string TemplateDirectory = Path.Combine(RepositoryPaths.Root(), "templates", "Loom.Templates", "content", "workflow");

    [Fact]
    public void TheTemplatesLoomVersion_IsTheVersionBeingPacked()
    {
        var props = XDocument.Load(Path.Combine(RepositoryPaths.Root(), "Directory.Build.props"));
        var version = props.Descendants("Version").Single().Value;

        var template = JsonNode.Parse(File.ReadAllText(Path.Combine(TemplateDirectory, ".template.config", "template.json")))!;

        Assert.Equal(version, template["symbols"]!["loomVersion"]!["defaultValue"]!.GetValue<string>());
    }

    // Built against this repository's source rather than the published packages, so a change to
    // Loom's API that would break the template fails here, before it's released.
    [Fact]
    public async Task TheTemplatesWorkflow_BuildsAgainstThisSource_AndListsItsTargets()
    {
        var source = File.ReadAllText(Path.Combine(TemplateDirectory, "workflow.loom.cs"));
        var root = RepositoryPaths.Root();
        var workflow = PackageReference().Replace(source, match =>
        {
            var project = Path.Combine(root, "src", $"Loom.{match.Groups["name"].Value}", $"Loom.{match.Groups["name"].Value}.csproj");
            Assert.True(File.Exists(project), $"No project for {match.Value}.");
            return $"#:project {project}";
        });
        Assert.DoesNotContain("LOOM_VERSION", workflow);

        var directory = Directory.CreateTempSubdirectory("loom-template-");
        try
        {
            // The same SDK as the repository's own build: outside the repo the newest one installed
            // would be used, targeting a framework the repo's SDK can't build the projects for.
            File.Copy(Path.Combine(root, "global.json"), Path.Combine(directory.FullName, "global.json"));
            var file = Path.Combine(directory.FullName, "workflow.loom.cs");
            File.WriteAllText(file, workflow.Replace("SOLUTION_PATH", "app.slnx").Replace("LoomApp", "demo"));

            var (exitCode, output) = await RunAsync(directory.FullName, "run", file, "--", "--list");

            Assert.True(exitCode == 0, output);
            Assert.Contains("test (default)", output);
            Assert.Contains("pack", output);
            Assert.Contains("configuration", output);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [GeneratedRegex(@"^#:package LoomRunner\.(?<name>[\w.]+)@LOOM_VERSION\r?$", RegexOptions.Multiline)]
    private static partial Regex PackageReference();

    private static async Task<(int ExitCode, string Output)> RunAsync(string workingDirectory, params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        // dotnet test sets these for its own SDK; the child picks its SDK from global.json instead.
        foreach (var name in new[] { "MSBuildExtensionsPath", "MSBuildSDKsPath", "MSBUILD_EXE_PATH", "DOTNET_HOST_PATH", "MSBuildLoadMicrosoftTargetsReadOnly" })
        {
            start.Environment.Remove(name);
        }

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        await process.WaitForExitAsync(timeout.Token);
        return (process.ExitCode, await stdout + await stderr);
    }
}
