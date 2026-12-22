namespace Loom.Cli.Tests;

internal static class RepositoryPaths
{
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
