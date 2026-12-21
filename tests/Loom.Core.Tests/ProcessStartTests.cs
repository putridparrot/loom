using System.Text;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Core.Tests;

public sealed class ProcessStartTests : IDisposable
{
    // A space in the path exercises cmd.exe's quote handling.
    private readonly string _directory = Directory.CreateTempSubdirectory("loom batch ").FullName;
    private readonly string? _originalPath = Environment.GetEnvironmentVariable("PATH");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("PATH", _originalPath);
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task RunAsync_AMissingExecutableIsALoomTaskException()
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync("loom-no-such-tool", []));

        Assert.Contains("loom-no-such-tool", ex.Message);
    }

    [Fact]
    public async Task RunAsync_FindsABatchFileOnPathAndPassesArgumentsLiterally()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        AddBatchFile();

        var output = await RunAsync("loom-batch-tool", ["plain", "two words", "a&echo INJECTED", "pkg@^1.0", "x|y", "!PATH!"]);

        Assert.Equal("""plain "two words" "a&echo INJECTED" "pkg@^1.0" "x|y" "!PATH!" """.Trim(), output.Trim());
    }

    [Theory]
    [InlineData("a\" & echo INJECTED")]
    [InlineData("%PATH%")]
    [InlineData("a\nb")]
    public async Task RunAsync_RejectsBatchArgumentsThatCannotBePassedSafely(string argument)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        AddBatchFile();

        await Assert.ThrowsAsync<LoomTaskException>(() => RunAsync("loom-batch-tool", [argument]));
    }

    private void AddBatchFile()
    {
        File.WriteAllText(Path.Combine(_directory, "loom-batch-tool.cmd"), "@echo off\r\necho %*\r\n");
        Environment.SetEnvironmentVariable("PATH", _directory + Path.PathSeparator + _originalPath);
    }

    private static async Task<string> RunAsync(string fileName, string[] arguments)
    {
        var output = new StringBuilder();
        await ProcessRunner.RunAsync(fileName, arguments, Directory.GetCurrentDirectory(), NullLogger.Instance, CancellationToken.None, output);
        return output.ToString();
    }
}
