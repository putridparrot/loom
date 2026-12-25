using System.Reflection;
using System.Xml.Linq;
using Loom.Core;
using Loom.Tasks;
using Loom.Tasks.Azure;
using Loom.Tasks.DotNet;
using Loom.Tasks.Git;
using Loom.Tasks.GitHub;

namespace Loom.Cli.Tests;

/// <summary>The XML docs the packages ship, which editors show when hovering over a task in a C# workflow.</summary>
public class DocumentationTests
{
    public static TheoryData<Type> Assemblies => [typeof(ITask), typeof(ExecTask), typeof(DotNetBuildTask), typeof(GitVersionTask), typeof(GitHubReleaseTask), typeof(KeyVaultSecretTask)];

    [Theory]
    [MemberData(nameof(Assemblies))]
    public void EveryTask_HasASummary_NamingTheVariablesItAlwaysSets(Type typeInAssembly)
    {
        var assembly = typeInAssembly.Assembly;
        var summaries = XDocument.Load(Path.ChangeExtension(assembly.Location, ".xml")).Descendants("member")
            .ToDictionary(member => member.Attribute("name")!.Value, member => member.Element("summary")?.Value ?? "");
        Assert.NotEmpty(summaries);

        foreach (var type in assembly.GetExportedTypes().Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(ITask))))
        {
            var summary = summaries.GetValueOrDefault($"T:{type.FullName}", "");
            Assert.False(string.IsNullOrWhiteSpace(summary), $"{type.Name} has no summary.");

            if (type.IsAssignableTo(typeof(ISetsVariables)))
            {
                var task = (ISetsVariables)CreateTask(type);
                Assert.All(task.VariablesSet(new Dictionary<string, string>()), name => Assert.Contains(name, summary));
            }
        }
    }

    // Some tasks take optional constructor arguments, for tests.
    private static object CreateTask(Type type)
    {
        var constructor = type.GetConstructors().MinBy(constructor => constructor.GetParameters().Length)!;
        return constructor.Invoke(constructor.GetParameters().Select(parameter => parameter.HasDefaultValue ? parameter.DefaultValue : null).ToArray());
    }
}
