using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Testing;

/// <summary>
/// An <see cref="IProcessRunner"/> that starts nothing: it records every process a task asks to run
/// and answers with scripted output and exit codes (exit code 0 and no output unless told
/// otherwise). The output is handled as a real run handles it: logged and captured as the request's
/// <see cref="ProcessRunOptions"/> say. Safe to use from steps that run at the same time.
/// </summary>
public sealed class FakeProcessRunner : IProcessRunner
{
    private readonly List<(Func<ProcessRequest, bool> Matches, FakeProcessResult Result)> _responses = [];
    private readonly List<ProcessRequest> _requests = [];
    private readonly object _lock = new();

    /// <summary>Every request so far, in the order they were made.</summary>
    public IReadOnlyList<ProcessRequest> Requests
    {
        get
        {
            lock (_lock)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>The only request; throws when there were none or more than one.</summary>
    public ProcessRequest Single
    {
        get
        {
            var requests = Requests;
            return requests.Count == 1
                ? requests[0]
                : throw new InvalidOperationException(
                    requests.Count == 0
                        ? "No process was run."
                        : $"{requests.Count} processes were run, not one: {string.Join("; ", CommandLines)}");
        }
    }

    /// <summary>Each request as one line, the program and then its arguments separated by spaces, for an easy comparison.</summary>
    public IReadOnlyList<string> CommandLines =>
        [.. Requests.Select(request => string.Join(' ', request.Arguments.Prepend(request.FileName)))];

    /// <summary>
    /// Answers each request that <paramref name="matches"/> with <paramref name="exitCode"/>, and with
    /// <paramref name="output"/> and <paramref name="error"/> as its standard output and error (split
    /// into lines). When several rules match a request, the one added last wins.
    /// </summary>
    public FakeProcessRunner Respond(Func<ProcessRequest, bool> matches, int exitCode = 0, string? output = null, string? error = null)
    {
        ArgumentNullException.ThrowIfNull(matches);
        lock (_lock)
        {
            _responses.Add((matches, new FakeProcessResult(exitCode, output, error)));
        }

        return this;
    }

    /// <summary>Answers each request for the program <paramref name="fileName"/>, e.g. <c>git</c>.</summary>
    public FakeProcessRunner RespondToProgram(string fileName, int exitCode = 0, string? output = null, string? error = null) =>
        Respond(request => string.Equals(request.FileName, fileName, StringComparison.OrdinalIgnoreCase), exitCode, output, error);

    /// <summary>Answers each request with <paramref name="argument"/> among its arguments.</summary>
    public FakeProcessRunner RespondWhenArgument(string argument, int exitCode = 0, string? output = null, string? error = null) =>
        Respond(request => request.Arguments.Contains(argument), exitCode, output, error);

    /// <summary>Answers every request.</summary>
    public FakeProcessRunner RespondToAll(int exitCode = 0, string? output = null, string? error = null) =>
        Respond(_ => true, exitCode, output, error);

    /// <summary>Forgets the requests made so far, keeping the scripted answers.</summary>
    public void ClearRequests()
    {
        lock (_lock)
        {
            _requests.Clear();
        }
    }

    /// <inheritdoc />
    public Task<int> RunAsync(ProcessRequest request, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(logger);
        cancellationToken.ThrowIfCancellationRequested();

        FakeProcessResult? result;
        lock (_lock)
        {
            _requests.Add(request);
            result = _responses.LastOrDefault(response => response.Matches(request)).Result;
        }

        result ??= new FakeProcessResult(0, null, null);
        var options = request.Options;
        foreach (var line in Lines(result.Output))
        {
            if (options.LogStandardOutput)
            {
                logger.LogInformation("{Line}", line);
            }

            options.CapturedOutput?.AppendLine(line);
        }

        var errorLevel = options.StandardErrorIsProgress ? LogLevel.Information : LogLevel.Warning;
        foreach (var line in Lines(result.Error))
        {
            if (options.LogStandardError)
            {
                logger.Log(errorLevel, "{Line}", line);
            }

            options.CapturedError?.AppendLine(line);
        }

        return Task.FromResult(result.ExitCode);
    }

    private static string[] Lines(string? text) =>
        string.IsNullOrEmpty(text) ? [] : text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    private sealed record FakeProcessResult(int ExitCode, string? Output, string? Error);
}
