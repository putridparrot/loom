namespace Loom.Cli.Tests;

internal static class RepositoryPaths
{
    /// <summary>Test classes that build Loom's projects share this collection, so two builds never write the same files at once.</summary>
    public const string BuildsLoomFromSource = "Builds Loom from source";

    /// <summary>What <c>dotnet test</c> sets for its own SDK, which a <c>dotnet</c> that a test starts mustn't inherit.</summary>
    public static readonly string[] SdkVariables =
        ["MSBuildExtensionsPath", "MSBuildSDKsPath", "MSBUILD_EXE_PATH", "DOTNET_HOST_PATH", "MSBuildLoadMicrosoftTargetsReadOnly"];

    /// <summary>The folder holding Loom.slnx, found above the test output directory.</summary>
    public static string Root()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Loom.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Loom.slnx not found above the test output directory.");
    }
}
