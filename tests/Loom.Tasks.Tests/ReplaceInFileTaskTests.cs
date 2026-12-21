using System.Text;
using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class ReplaceInFileTaskTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-replace-tests-").FullName;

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
    public async Task ExecuteAsync_ReplacesPlainTextInEveryMatchingFile()
    {
        Write("a.txt", "version = 0.0.0; again 0.0.0");
        Write("sub/b.txt", "0.0.0");
        Write("c.md", "0.0.0");

        var task = new ReplaceInFileTask { Files = ["**/*.txt"], Find = "0.0.0", Replace = "$(version)" };
        var context = NewContext();
        context.Workflow.Variables["version"] = "1.2.3";

        await task.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("version = 1.2.3; again 1.2.3", Read("a.txt"));
        Assert.Equal("1.2.3", Read("sub/b.txt"));
        Assert.Equal("0.0.0", Read("c.md"));
    }

    [Fact]
    public async Task ExecuteAsync_TreatsPlainTextLiterally()
    {
        Write("a.txt", "a.b and axb");

        await new ReplaceInFileTask { Files = ["a.txt"], Find = "a.b", Replace = "$1" }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal("$1 and axb", Read("a.txt"));
    }

    [Fact]
    public async Task ExecuteAsync_ReplacesARegexWithGroups()
    {
        Write("app.csproj", "<Version>0.1.0</Version>");

        var context = NewContext(new()
        {
            ["files"] = "*.csproj",
            ["find"] = @"<Version>([^<]*)</Version>",
            ["replace"] = "<Version>2.0.0</Version><!-- was $1 -->",
            ["regex"] = "true",
        });
        await new ReplaceInFileTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("<Version>2.0.0</Version><!-- was 0.1.0 -->", Read("app.csproj"));
    }

    [Fact]
    public async Task ExecuteAsync_KeepsAByteOrderMark()
    {
        var path = Path.Combine(_root, "bom.txt");
        await File.WriteAllTextAsync(path, "hello £", new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        await new ReplaceInFileTask { Files = ["bom.txt"], Find = "hello", Replace = "goodbye" }.ExecuteAsync(NewContext(), CancellationToken.None);

        var bytes = await File.ReadAllBytesAsync(path);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal("goodbye £", Read("bom.txt"));
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotAddAByteOrderMark()
    {
        var path = Path.Combine(_root, "plain.txt");
        await File.WriteAllTextAsync(path, "hello £", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        await new ReplaceInFileTask { Files = ["plain.txt"], Find = "hello", Replace = "goodbye" }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal(Encoding.UTF8.GetBytes("goodbye £"), await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task ExecuteAsync_FailsWhenNothingMatches()
    {
        Write("a.txt", "nothing here");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new ReplaceInFileTask { Files = ["a.txt"], Find = "missing" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("missing", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_FailsWhenNoFileMatches()
    {
        await Assert.ThrowsAsync<LoomTaskException>(() =>
            new ReplaceInFileTask { Files = ["*.none"], Find = "x" }.ExecuteAsync(NewContext(), CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_CanAllowNoMatches()
    {
        Write("a.txt", "nothing here");

        await new ReplaceInFileTask { Files = ["a.txt"], Find = "missing", FailIfNotFound = false }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal("nothing here", Read("a.txt"));
    }

    [Fact]
    public async Task ExecuteAsync_RejectsAnInvalidRegex()
    {
        Write("a.txt", "x");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new ReplaceInFileTask { Files = ["a.txt"], Find = "(", Regex = true }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("find", ex.Message);
    }

    private void Write(string relative, string content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine(_root, relative));

    private StepContext NewContext(Dictionary<string, string>? inputs = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance },
        DisplayName = "replace-in-file",
        Inputs = inputs ?? [],
    };
}
