using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tests.Shared;

/// <summary>
/// Records every process a task asks to run instead of starting it, and answers with scripted
/// output and exit codes (0 and no output unless told otherwise). Output is handled the way
/// <see cref="SystemProcessRunner"/> handles it: logged and captured as the options say.
/// </summary>
internal sealed class FakeProcessRunner : IProcessRunner
{
    private readonly List<(Func<ProcessRequest, bool> Matches, FakeProcessResult Result)> _responses = [];
    private readonly List<ProcessRequest> _requests = [];

    /// <summary>Every request so far, in order.</summary>
    public IReadOnlyList<ProcessRequest> Requests
    {
        get
        {
            lock (_requests)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>The single request, failing the test when there were none or several.</summary>
    public ProcessRequest Single => Assert.Single(Requests);

    /// <summary>Each request as it could be typed: the program, then its arguments.</summary>
    public IReadOnlyList<string> CommandLines =>
        [.. Requests.Select(request => string.Join(' ', request.Arguments.Prepend(request.FileName)))];

    /// <summary>Answers a request that <paramref name="matches"/>; the last matching rule wins.</summary>
    public FakeProcessRunner Respond(Func<ProcessRequest, bool> matches, int exitCode = 0, string? output = null, string? error = null)
    {
        _responses.Add((matches, new FakeProcessResult(exitCode, output, error)));
        return this;
    }

    /// <summary>Answers every request whose arguments contain <paramref name="argument"/>.</summary>
    public FakeProcessRunner RespondWhenArgument(string argument, int exitCode = 0, string? output = null, string? error = null) =>
        Respond(request => request.Arguments.Contains(argument), exitCode, output, error);

    /// <summary>Answers every request.</summary>
    public FakeProcessRunner RespondToAll(int exitCode = 0, string? output = null, string? error = null) =>
        Respond(_ => true, exitCode, output, error);

    public Task<int> RunAsync(ProcessRequest request, ILogger logger, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_requests)
        {
            _requests.Add(request);
        }

        var result = _responses.LastOrDefault(response => response.Matches(request)).Result ?? new FakeProcessResult(0, null, null);
        var options = request.Options;
        foreach (var line in Lines(result.Output))
        {
            if (options.LogStandardOutput)
            {
                logger.LogInformation("{Line}", line);
            }

            options.CapturedOutput?.AppendLine(line);
        }

        foreach (var line in Lines(result.Error))
        {
            if (options.LogStandardError)
            {
                logger.Log(options.StandardErrorIsProgress ? LogLevel.Information : LogLevel.Warning, "{Line}", line);
            }

            options.CapturedError?.AppendLine(line);
        }

        return Task.FromResult(result.ExitCode);
    }

    private static IEnumerable<string> Lines(string? text) =>
        text is null ? [] : text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    private sealed record FakeProcessResult(int ExitCode, string? Output, string? Error);
}
