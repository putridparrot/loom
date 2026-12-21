using System.Formats.Tar;
using System.IO.Compression;
using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class UnzipTaskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-unzip-tests-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task ExecuteAsync_ExtractsAZip()
    {
        CreateZip("tools.zip", ("bin/tool.txt", "tool"), ("readme.txt", "read me"));

        await new UnzipTask { Archive = "tools.zip", To = "out" }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal("tool", Read("out/bin/tool.txt"));
        Assert.Equal("read me", Read("out/readme.txt"));
    }

    [Theory]
    [InlineData("tools.tar.gz")]
    [InlineData("tools.tgz")]
    [InlineData("tools.tar")]
    public async Task ExecuteAsync_ExtractsATar(string name)
    {
        CreateTar(name, gzip: !name.EndsWith(".tar", StringComparison.Ordinal), ("bin/tool.txt", "tool"));

        var context = NewContext(new() { ["archive"] = name, ["to"] = "out" });
        await new UnzipTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("tool", Read("out/bin/tool.txt"));
    }

    [Fact]
    public async Task ExecuteAsync_OverwritesByDefault()
    {
        CreateZip("a.zip", ("file.txt", "new"));
        Directory.CreateDirectory(Path.Combine(_root, "out"));
        await File.WriteAllTextAsync(Path.Combine(_root, "out", "file.txt"), "old");

        await new UnzipTask { Archive = "a.zip", To = "out" }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal("new", Read("out/file.txt"));
    }

    [Fact]
    public async Task ExecuteAsync_FailsOnAnExistingFileWhenNotOverwriting()
    {
        CreateZip("a.zip", ("file.txt", "new"));
        Directory.CreateDirectory(Path.Combine(_root, "out"));
        await File.WriteAllTextAsync(Path.Combine(_root, "out", "file.txt"), "old");

        await Assert.ThrowsAsync<LoomTaskException>(() =>
            new UnzipTask { Archive = "a.zip", To = "out", Overwrite = false }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Equal("old", Read("out/file.txt"));
    }

    [Fact]
    public async Task ExecuteAsync_RefusesAnEntryOutsideTheDestination()
    {
        CreateZip("evil.zip", ("../escaped.txt", "nope"));

        await Assert.ThrowsAsync<LoomTaskException>(() =>
            new UnzipTask { Archive = "evil.zip", To = "out" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.False(File.Exists(Path.Combine(_root, "escaped.txt")));
    }

    [Fact]
    public async Task ExecuteAsync_FailsForAMissingArchive()
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new UnzipTask { Archive = "missing.zip", To = "out" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("missing.zip", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_FailsForAnUnknownFormat()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "a.rar"), "x");

        await Assert.ThrowsAsync<LoomTaskException>(() =>
            new UnzipTask { Archive = "a.rar", To = "out" }.ExecuteAsync(NewContext(), CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_FailsForACorruptZip()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "bad.zip"), "not a zip");

        await Assert.ThrowsAsync<LoomTaskException>(() =>
            new UnzipTask { Archive = "bad.zip", To = "out" }.ExecuteAsync(NewContext(), CancellationToken.None));
    }

    private void CreateZip(string name, params (string Path, string Content)[] entries)
    {
        using var zip = ZipFile.Open(Path.Combine(_root, name), ZipArchiveMode.Create);
        foreach (var (path, content) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(path).Open());
            writer.Write(content);
        }
    }

    private void CreateTar(string name, bool gzip, params (string Path, string Content)[] entries)
    {
        using var file = File.Create(Path.Combine(_root, name));
        using Stream stream = gzip ? new GZipStream(file, CompressionLevel.Fastest) : file;
        using var tar = new TarWriter(stream);
        foreach (var (path, content) in entries)
        {
            var entry = new PaxTarEntry(TarEntryType.RegularFile, path) { DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content)) };
            tar.WriteEntry(entry);
        }
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine(_root, relative));

    private StepContext NewContext(Dictionary<string, string>? inputs = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance },
        DisplayName = "unzip",
        Inputs = inputs ?? [],
    };
}
