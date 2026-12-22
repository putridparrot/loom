using System.Diagnostics;
using System.Security.Cryptography;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Downloads a URL to a file, for example a tool to <c>unzip</c>. The file is written under a
/// temporary name and moved into place only when complete, and when <see cref="Sha256"/> is given,
/// only if its hash matches, so a failed or tampered download never leaves a file behind.
/// </summary>
[TaskDescription("Downloads a URL to a file. The file only appears once the download is complete and, when a hash is given, matches it.")]
public sealed class DownloadFileTask : ITask
{
    // One client for every download; each request has its own time limit.
    private static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan };

    public string Name => "download-file";

    /// <summary>An http or https URL. Required.</summary>
    [TaskInput(Required = true, Description = "The http or https URL to download.")]
    public InputString Url { get; init; }

    /// <summary>The file to write, relative to the working directory. Required. Its folder is created if needed.</summary>
    [TaskInput(Required = true, Description = "The file to write, relative to the working directory. Its folder is created if needed.")]
    public InputString Output { get; init; }

    /// <summary>The file's expected SHA-256 hash, in hex. When given, a download that doesn't match fails.</summary>
    [TaskInput(Description = "The file's expected SHA-256 hash, in hex. When given, a download that doesn't match fails.")]
    public InputString Sha256 { get; init; }

    /// <summary>Request headers as <c>Name: value</c> items, e.g. <c>Authorization: Bearer $(token)</c>.</summary>
    [TaskInput(Description = "Request headers as Name: value items, e.g. Authorization: Bearer $(token).")]
    public IReadOnlyList<InputString>? Headers { get; init; }

    /// <summary>Replace an existing file. Defaults to true; false makes one an error.</summary>
    [TaskInput(Description = "Replace an existing file. Defaults to true; false makes an existing file an error.")]
    public bool? Overwrite { get; init; }

    /// <summary>How long the whole download may take. Defaults to 300.</summary>
    [TaskInput(Description = "How long the whole download may take, in seconds. Defaults to 300.")]
    public int? TimeoutSeconds { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "url", "output", "sha256", "headers", "overwrite", "timeoutSeconds");
        var url = options.GetRequired("url", Url);
        var output = FilePaths.Resolve(context, options.GetRequired("output", Output));
        var expectedHash = options.GetOptional("sha256", Sha256)?.Trim();
        var overwrite = options.GetBool("overwrite", Overwrite, defaultValue: true);
        var timeoutSeconds = options.GetInt("timeoutSeconds", TimeoutSeconds) ?? 300;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': '{url}' isn't an http or https URL.");
        }

        if (timeoutSeconds < 1)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': 'timeoutSeconds' must be at least 1, got {timeoutSeconds}.");
        }

        if (expectedHash is not null && (expectedHash.Length != 64 || !expectedHash.All(char.IsAsciiHexDigit)))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': 'sha256' must be 64 hex digits.");
        }

        if (!overwrite && File.Exists(output))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': '{output}' already exists and overwrite is false.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        foreach (var header in options.GetList("headers", Headers))
        {
            var separator = header.IndexOf(':');
            if (separator <= 0 || !request.Headers.TryAddWithoutValidation(header[..separator].Trim(), header[(separator + 1)..].Trim()))
            {
                throw new LoomTaskException($"Step '{context.DisplayName}': 'headers' expects 'Name: value' items; one isn't valid.");
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var temporary = output + ".loom-download";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        var clock = Stopwatch.StartNew();

        try
        {
            string actualHash;
            long bytes;
            using (var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                {
                    throw new LoomTaskException($"Step '{context.DisplayName}': downloading '{url}' failed with status {(int)response.StatusCode}.");
                }

                await using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                await using var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                int read;
                bytes = 0;
                while ((read = await source.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                    bytes += read;
                }

                actualHash = Convert.ToHexStringLower(hash.GetHashAndReset());
            }

            if (expectedHash is not null && !string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new LoomTaskException(
                    $"Step '{context.DisplayName}': '{url}' has SHA-256 {actualHash}, not the expected {expectedHash.ToLowerInvariant()}. The file was not kept.");
            }

            File.Move(temporary, output, overwrite: true);
            context.Workflow.Logger.LogInformation(
                "Downloaded {Bytes:N0} bytes to '{Output}' in {Seconds:0.0}s{Checked}", bytes, output, clock.Elapsed.TotalSeconds, expectedHash is null ? "" : " (SHA-256 checked)");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': downloading '{url}' took longer than {timeoutSeconds}s.");
        }
        catch (HttpRequestException ex)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': downloading '{url}' failed: {ex.Message}", ex);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
