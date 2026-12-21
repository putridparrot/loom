using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Loom.Core.Tests;

/// <summary>Compiles a small C# source string into a real .dll on disk, so <see cref="PluginLoaderTests"/> can exercise <see cref="PluginLoader"/> against a genuinely separate compiled assembly instead of a statically-referenced type.</summary>
internal static class PluginFixtureCompiler
{
    public static string CompileToDirectory(string source, string assemblyName, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);

        var syntaxTree = CSharpSyntaxTree.ParseText(source);
        // Only the default context's assemblies: plugins loaded by earlier tests are in their own
        // contexts, and on Linux their temp folders may already be deleted.
        var references = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrEmpty(a.Location) && File.Exists(a.Location)
                && System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(a) == System.Runtime.Loader.AssemblyLoadContext.Default)
            .Select(a => (MetadataReference)MetadataReference.CreateFromFile(a.Location))
            .ToList();

        var compilation = CSharpCompilation.Create(
            assemblyName,
            [syntaxTree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var dllPath = Path.Combine(outputDirectory, $"{assemblyName}.dll");
        var result = compilation.Emit(dllPath);

        if (!result.Success)
        {
            var errors = string.Join(Environment.NewLine, result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
            throw new InvalidOperationException($"Failed to compile plugin fixture '{assemblyName}':{Environment.NewLine}{errors}");
        }

        return dllPath;
    }
}
