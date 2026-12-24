using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Loom.Core;

internal enum DoctorStatus
{
    Ok,

    /// <summary>Worth knowing, but the targets asked about can run.</summary>
    Warning,

    /// <summary>The targets asked about can't run.</summary>
    Fail,
}

/// <summary>One thing <c>loom doctor</c> checked, and how to put it right if it's wrong.</summary>
internal sealed record DoctorCheck(string Name, DoctorStatus Status, string Message, string? Fix = null);

/// <summary>What <c>loom doctor</c> found.</summary>
/// <param name="Workflow">The workflow's name.</param>
/// <param name="About">What it was asked about, e.g. <c>target 'ci'</c>.</param>
/// <param name="Checks">What it checked.</param>
/// <param name="NotChecked">What it couldn't check.</param>
internal sealed record DoctorReport(string Workflow, string About, IReadOnlyList<DoctorCheck> Checks, IReadOnlyList<string> NotChecked)
{
    public bool Ok => Checks.All(check => check.Status != DoctorStatus.Fail);

    /// <summary>Prints the report, and returns the exit code: 1 if anything failed.</summary>
    public int Print(bool json, Func<string, string>? redact = null)
    {
        redact ??= text => text;
        Console.Out.Write(json ? Json(redact) : Text(redact));
        return Ok ? 0 : 1;
    }

    private string Text(Func<string, string> redact)
    {
        var text = new StringBuilder().AppendLine($"{Workflow}: checking that this machine can run {About}").AppendLine();
        var width = Checks.Select(check => redact(check.Name).Length).DefaultIfEmpty().Max();
        foreach (var check in Checks)
        {
            // Words rather than ticks, which not every console on Windows can show.
            var status = check.Status switch { DoctorStatus.Ok => "ok  ", DoctorStatus.Warning => "warn", _ => "FAIL" };
            text.AppendLine($"  {status}  {redact(check.Name).PadRight(width)}  {redact(check.Message)}");
            if (check.Fix is not null)
            {
                text.AppendLine($"        {new string(' ', width)}  {redact(check.Fix)}");
            }
        }

        if (NotChecked.Count > 0)
        {
            text.AppendLine().AppendLine("Not checked:");
            foreach (var item in NotChecked)
            {
                text.AppendLine($"  {redact(item)}");
            }
        }

        var failed = Checks.Count(check => check.Status == DoctorStatus.Fail);
        var warnings = Checks.Count(check => check.Status == DoctorStatus.Warning);
        var also = warnings == 0 ? "" : $", {warnings} warning{(warnings == 1 ? "" : "s")}";
        return text.AppendLine()
            .AppendLine(failed == 0 ? $"No problems found{also}." : $"Found {failed} problem{(failed == 1 ? "" : "s")}{also}.")
            .ToString();
    }

    private string Json(Func<string, string> redact)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            json.WriteNumber("version", 1);
            json.WriteString("workflow", Workflow);
            json.WriteBoolean("ok", Ok);
            json.WriteStartArray("checks");
            foreach (var check in Checks)
            {
                json.WriteStartObject();
                json.WriteString("name", redact(check.Name));
                json.WriteString("status", check.Status switch { DoctorStatus.Ok => "ok", DoctorStatus.Warning => "warning", _ => "fail" });
                json.WriteString("message", redact(check.Message));
                if (check.Fix is null)
                {
                    json.WriteNull("fix");
                }
                else
                {
                    json.WriteString("fix", redact(check.Fix));
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteStartArray("notChecked");
            foreach (var item in NotChecked)
            {
                json.WriteStringValue(redact(item));
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }
}

/// <summary>Checks the .NET SDK that <c>dotnet</c> would use in a folder.</summary>
internal static class DotNetSdk
{
    public const string CheckName = ".NET SDK";

    /// <summary>
    /// Asks <c>dotnet</c> itself, since it's what decides whether a <c>global.json</c> can be met.
    /// </summary>
    /// <param name="directory">Where dotnet would run.</param>
    /// <param name="processes">What to start it with.</param>
    /// <param name="minimum">The oldest major version that will do, if there is one.</param>
    /// <param name="cancellationToken">Stops it.</param>
    public static async Task<DoctorCheck> CheckAsync(string directory, IProcessRunner processes, int? minimum, CancellationToken cancellationToken)
    {
        var (exitCode, version) = await RunAsync("--version").ConfigureAwait(false);
        var globalJson = FindGlobalJson(directory);
        var asked = globalJson is null ? null : RequestedVersion(globalJson);
        if (exitCode != 0)
        {
            var (_, list) = await RunAsync("--list-sdks").ConfigureAwait(false);
            var installed = list.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line => line.Split(' ')[0]).ToList();
            return installed.Count == 0
                ? new DoctorCheck(CheckName, DoctorStatus.Fail, "dotnet is installed, but without an SDK", Programs.Fix("dotnet"))
                : new DoctorCheck(
                    CheckName,
                    DoctorStatus.Fail,
                    $"{globalJson ?? "global.json"} asks for {asked ?? "an SDK"}, and none of those installed will do: {string.Join(", ", installed)}",
                    $"Install {(asked is null ? "it" : $"SDK {asked}")}: https://dotnet.microsoft.com/download, or change global.json's version or rollForward.");
        }

        // A first run may say hello before it says the version.
        version = version.Split('\n').Last().Trim();
        if (minimum is not null && LoomVersion.Parse(version) is { } parsed && parsed.Major < minimum)
        {
            return new DoctorCheck(
                CheckName,
                DoctorStatus.Fail,
                $"{version}{(asked is null ? "" : $", which {globalJson} asks for")}; a C# workflow needs {minimum} or later",
                $"Install SDK {minimum}: https://dotnet.microsoft.com/download{(asked is null ? "" : ", and change global.json")}");
        }

        return new DoctorCheck(CheckName, DoctorStatus.Ok, asked is null ? version : $"{version} (global.json asks for {asked})");

        async Task<(int ExitCode, string Output)> RunAsync(string argument)
        {
            var output = new StringBuilder();
            var code = await processes.RunAsync(
                new ProcessRequest("dotnet", [argument], directory, new ProcessRunOptions { CapturedOutput = output, LogStandardOutput = false, LogStandardError = false }),
                Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
                cancellationToken).ConfigureAwait(false);
            return (code, output.ToString().Trim());
        }
    }

    private static string? FindGlobalJson(string directory)
    {
        for (var folder = Path.GetFullPath(directory); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            var path = Path.Combine(folder, "global.json");
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private static string? RequestedVersion(string globalJson)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(globalJson), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return json.RootElement.TryGetProperty("sdk", out var sdk) && sdk.TryGetProperty("version", out var version) ? version.GetString() : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // Only for the message; dotnet has the last word on the file.
            return null;
        }
    }
}
