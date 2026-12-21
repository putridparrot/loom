using System.IO.Compression;
using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public sealed class FileTaskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-file-tasks-").FullName;

    public FileTaskTests()
    {
        foreach (var file in new[] { "src/a.txt", "src/b.log", "src/sub/c.txt", "src/sub/d.txt" })
        {
            Write(file, file);
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task CopyFiles_KeepsFoldersAndAppliesExcludes()
    {
        await RunAsync(new CopyFilesTask { From = "src", Files = ["**/*.txt", "!sub/d.txt"], To = "out" });

        Assert.Equal(["a.txt", Path.Combine("sub", "c.txt")], Files("out"));
        Assert.Equal("src/sub/c.txt", File.ReadAllText(Path.Combine(_root, "out", "sub", "c.txt")));
    }

    [Fact]
    public async Task CopyFiles_Flattens()
    {
        await RunAsync(new CopyFilesTask { From = "src", Files = ["**/c.txt", "a.txt"], To = "out", Flatten = true });

        Assert.Equal(["a.txt", "c.txt"], Files("out"));
    }

    [Fact]
    public async Task CopyFiles_FailsWhenFlatteningWouldOverwrite()
    {
        Write("src/other/a.txt", "x");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync(new CopyFilesTask { From = "src", Files = ["**/a.txt"], To = "out", Flatten = true }));

        Assert.Contains("would both be copied", ex.Message);
        Assert.False(Directory.Exists(Path.Combine(_root, "out")));
    }

    [Fact]
    public async Task CopyFiles_KeepsAnExistingFileWhenNotOverwriting()
    {
        Write("out/a.txt", "already here");

        await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync(new CopyFilesTask { From = "src", Files = ["a.txt"], To = "out", Overwrite = false }));
        Assert.Equal("already here", File.ReadAllText(Path.Combine(_root, "out", "a.txt")));

        await RunAsync(new CopyFilesTask { From = "src", Files = ["a.txt"], To = "out" });
        Assert.Equal("src/a.txt", File.ReadAllText(Path.Combine(_root, "out", "a.txt")));
    }

    [Fact]
    public async Task CopyFiles_FailsWhenNothingMatches() =>
        Assert.Contains("no files", (await Assert.ThrowsAsync<LoomTaskException>(() =>
            RunAsync(new CopyFilesTask { From = "src", Files = ["*.dll"], To = "out" }))).Message);

    [Fact]
    public async Task CopyFiles_IntoAFolderInsideTheSourceSkipsEarlierOutput()
    {
        await RunAsync(new CopyFilesTask { From = "src", To = "src/copy" });
        await RunAsync(new CopyFilesTask { From = "src", To = "src/copy" });

        Assert.False(Directory.Exists(Path.Combine(_root, "src", "copy", "copy")));
    }

    [Fact]
    public async Task CopyFiles_TakesInputsToo()
    {
        await RunAsync(new CopyFilesTask(), inputs: new() { ["from"] = "src", ["to"] = "out", ["flatten"] = "true" }, lists: new() { ["files"] = ["sub/*.txt"] });

        Assert.Equal(["c.txt", "d.txt"], Files("out"));
    }

    [Fact]
    public async Task DeleteFiles_DeletesOnlyWhatMatches()
    {
        await RunAsync(new DeleteFilesTask { From = "src", Files = ["**/*.txt", "!sub/d.txt"] });

        Assert.Equal(["b.log", Path.Combine("sub", "d.txt")], Files("src"));
    }

    [Fact]
    public async Task DeleteFiles_NeedsAnIncludePattern()
    {
        await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync(new DeleteFilesTask { From = "src" }));
        await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync(new DeleteFilesTask { From = "src", Files = ["!*.txt"] }));
        Assert.Equal(4, Files("src").Count);
    }

    [Fact]
    public async Task DeleteFiles_IsFineWithAMissingDirectory() =>
        await RunAsync(new DeleteFilesTask { From = "missing", Files = ["*"] });

    [Fact]
    public async Task CleanDirectory_EmptiesExistingAndCreatesMissingDirectories()
    {
        var readOnly = Path.Combine(_root, "src", "sub", "c.txt");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);

        await RunAsync(new CleanDirectoryTask { Directories = ["src", "new/out"] });

        Assert.True(Directory.Exists(Path.Combine(_root, "src")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_root, "src")));
        Assert.True(Directory.Exists(Path.Combine(_root, "new", "out")));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("src/..")]
    public async Task CleanDirectory_RefusesTheWorkingDirectoryAndItsParents(string directory)
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync(new CleanDirectoryTask { Directories = ["new", directory] }));

        Assert.Contains("refusing", ex.Message);
        Assert.Equal(4, Files("src").Count);
        Assert.False(Directory.Exists(Path.Combine(_root, "new")), "no directory should be touched when one is refused");
    }

    [Fact]
    public async Task CleanDirectory_RefusesARoot() =>
        await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync(new CleanDirectoryTask { Directories = [Path.GetPathRoot(_root)!] }));

    [Fact]
    public async Task Zip_ZipsMatchingFilesWithForwardSlashes()
    {
        await RunAsync(new ZipTask { From = "src", Files = ["**/*.txt"], Output = "out/src.zip" });

        Assert.Equal(["a.txt", "sub/c.txt", "sub/d.txt"], ZipEntries("out/src.zip"));
        Assert.False(File.Exists(Path.Combine(_root, "out", "src.zip.tmp")));
    }

    [Fact]
    public async Task Zip_ReplacesAnExistingZipAndLeavesItselfOut()
    {
        await RunAsync(new ZipTask { From = "src", Output = "src/all.zip" });
        await RunAsync(new ZipTask { From = "src", Output = "src/all.zip" });

        Assert.Equal(["a.txt", "b.log", "sub/c.txt", "sub/d.txt"], ZipEntries("src/all.zip"));
    }

    [Fact]
    public async Task Zip_FailsWhenNothingMatches() =>
        await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync(new ZipTask { From = "src", Files = ["*.dll"], Output = "out.zip" }));

    [Theory]
    [MemberData(nameof(AllFileTasks))]
    public async Task EveryFileTask_RejectsAnUnknownInput(ITask task) =>
        Assert.Contains("unknown input(s): bogus", (await Assert.ThrowsAsync<LoomTaskException>(() =>
            RunAsync(task, inputs: new() { ["bogus"] = "x" }))).Message);

    public static TheoryData<ITask> AllFileTasks() => [new CopyFilesTask(), new DeleteFilesTask(), new CleanDirectoryTask(), new ZipTask(), new DockerPushTask()];

    private Task RunAsync(ITask task, Dictionary<string, string>? inputs = null, Dictionary<string, IReadOnlyList<string>>? lists = null) =>
        task.ExecuteAsync(
            new StepContext
            {
                Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance },
                DisplayName = task.Name,
                Inputs = inputs ?? [],
                ListInputs = lists ?? [],
            },
            CancellationToken.None);

    private void Write(string relative, string contents)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
    }

    private List<string> Files(string relative)
    {
        var directory = Path.Combine(_root, relative);
        return Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(directory, path))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private List<string> ZipEntries(string relative)
    {
        using var archive = ZipFile.OpenRead(Path.Combine(_root, relative));
        return archive.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal).ToList();
    }
}
