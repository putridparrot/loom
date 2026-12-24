using System.Text.Json;

namespace Loom.Core;

public sealed partial class Workflow
{
    /// <summary>
    /// The JSON written by <c>--report</c>. Written by hand with <see cref="Utf8JsonWriter"/>, which
    /// works in a file-based app (where reflection-based serialization is off) and keeps the
    /// property order stable. Names and messages are redacted like log output.
    /// </summary>
    private sealed record RunReport(
        string Workflow,
        string Target,
        int ExitCode,
        DateTimeOffset StartedAt,
        TimeSpan Duration,
        List<(string Name, TargetOutcome Outcome)> Targets,
        TargetOutcome? FinallyOutcome,
        List<StepRecord> Steps,
        List<StepFailure> Failures)
    {
        public void Write(string path, SecretRedactor redactor)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var stream = File.Create(path);
            using var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });

            json.WriteStartObject();
            json.WriteNumber("version", 1);
            json.WriteString("workflow", redactor.Redact(Workflow));
            json.WriteString("target", Target);
            json.WriteString("result", ExitCode switch
            {
                0 => "succeeded",
                CancelledExitCode => "cancelled",
                _ => "failed",
            });
            json.WriteNumber("exitCode", ExitCode);
            json.WriteString("startedAt", StartedAt);
            json.WriteNumber("durationSeconds", Seconds(Duration));

            json.WriteStartArray("targets");
            foreach (var (name, outcome) in Targets)
            {
                WriteTarget(json, name, outcome);
            }

            if (FinallyOutcome is not null)
            {
                WriteTarget(json, FinallyLabel, FinallyOutcome);
            }

            json.WriteEndArray();

            json.WriteStartArray("steps");
            foreach (var step in Steps.OrderBy(step => step.Started))
            {
                json.WriteStartObject();
                json.WriteString("target", step.Target);
                json.WriteString("name", redactor.Redact(step.Step));
                json.WriteBoolean("finally", step.Finally);
                json.WriteString("status", step.Status);
                json.WriteNumber("attempts", step.Attempts);
                json.WriteNumber("startSeconds", Seconds(step.Started));
                json.WriteNumber("durationSeconds", Seconds(step.Duration));
                if (step.Error is null)
                {
                    json.WriteNull("error");
                }
                else
                {
                    json.WriteString("error", redactor.Redact(step.Error));
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();

            json.WriteStartArray("failures");
            foreach (var failure in Failures)
            {
                json.WriteStartObject();
                json.WriteString("target", failure.Target);
                json.WriteString("step", redactor.Redact(failure.Step));
                json.WriteString("message", redactor.Redact(failure.Error.Message));
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        private static void WriteTarget(Utf8JsonWriter json, string name, TargetOutcome outcome)
        {
            json.WriteStartObject();
            json.WriteString("name", name);
            json.WriteString("status", outcome.Status switch
            {
                TargetStatus.Succeeded => "succeeded",
                TargetStatus.Failed => "failed",
                TargetStatus.SkippedCondition => "skipped-condition",
                TargetStatus.SkippedDependencyFailed => "skipped-dependency-failed",
                TargetStatus.UpToDate => "up-to-date",
                TargetStatus.NotAffected => "not-affected",
                _ => outcome.Duration is null ? "not-run" : "cancelled",
            });
            if (outcome.Duration is { } duration)
            {
                json.WriteNumber("durationSeconds", Seconds(duration));
            }
            else
            {
                json.WriteNull("durationSeconds");
            }

            json.WriteEndObject();
        }

        private static double Seconds(TimeSpan value) => Math.Round(value.TotalSeconds, 3);
    }
}
