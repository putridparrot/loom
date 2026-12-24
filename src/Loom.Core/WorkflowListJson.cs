using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Loom.Core;

public sealed partial class Workflow
{
    /// <summary>The target <c>--list</c> marks as the default: the declared one, or the only target.</summary>
    private string? DefaultTargetForList() => _defaultTargetName ?? (_targets.Count == 1 ? _targets.Keys.Single() : null);

    /// <summary>
    /// What <c>--list --json</c> prints, for editors and other tools: the same targets and
    /// parameters as <c>--list</c>. Written by hand with <see cref="Utf8JsonWriter"/>, like the
    /// run report, so it works in a file-based app and keeps a stable shape. A secret parameter's
    /// default isn't included. With <paramref name="affected"/>, only the targets that would run, each with why.
    /// </summary>
    private string ListJson(AffectedPlan? affected = null, SecretRedactor? redactor = null)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            var defaultName = DefaultTargetForList();

            json.WriteStartObject();
            json.WriteNumber("version", 1);
            json.WriteString("workflow", Name);
            WriteStringOrNull(json, "defaultTarget", defaultName is null ? null : _targets[defaultName].Name);

            json.WriteStartArray("targets");
            foreach (var target in ListedTargets(affected))
            {
                json.WriteStartObject();
                json.WriteString("name", target.Name);
                WriteStringOrNull(json, "description", target.DescriptionText);
                json.WriteBoolean("default", string.Equals(target.Name, defaultName, StringComparison.OrdinalIgnoreCase));
                WriteStrings(json, "dependsOn", target.Dependencies);
                WriteStrings(json, "requires", target.RequiredParameters);
                WriteStrings(json, "exclusive", target.ExclusiveResources);
                json.WriteBoolean("confirm", target.ConfirmationMessage is not null);
                if (affected is not null)
                {
                    json.WriteBoolean("affected", !affected.OnlyNeeded.Contains(target.Name));

                    // It may quote a pattern, which may use a secret.
                    var reason = affected.Reasons[target.Name];
                    json.WriteString("reason", redactor?.Redact(reason) ?? reason);
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();

            json.WriteStartArray("hooks");
            foreach (var (name, (targets, _)) in _hooks)
            {
                json.WriteStartObject();
                json.WriteString("name", name);
                WriteStrings(json, "targets", targets);
                json.WriteEndObject();
            }

            json.WriteEndArray();

            json.WriteStartArray("parameters");
            foreach (var parameter in _parameters)
            {
                json.WriteStartObject();
                json.WriteString("name", parameter.Name);
                WriteStringOrNull(json, "description", parameter.Description);
                json.WriteBoolean("required", parameter.DefaultValue is null);

                // Empty when every run needs it; otherwise only runs that include one of these targets.
                WriteStrings(json, "requiredBy", parameter.DefaultValue is null ? TargetsRequiring(parameter.Name) : []);
                json.WriteBoolean("secret", parameter.Secret);
                WriteStringOrNull(json, "default", parameter.Secret ? null : parameter.DefaultValue);
                WriteStringOrNull(json, "fromEnvironment", parameter.FromEnvironment);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    /// <summary>The targets <c>--list</c> shows: all of them, or those a change affects, less any left out with <c>--skip</c> or <c>--no-deps</c>.</summary>
    private List<TargetBuilder> ListedTargets(AffectedPlan? affected) =>
        _targets.Values.Where(target => affected is null || affected.Running.Contains(target.Name)).ToList();

    private static void WriteStringOrNull(Utf8JsonWriter json, string name, string? value)
    {
        if (value is null)
        {
            json.WriteNull(name);
        }
        else
        {
            json.WriteString(name, value);
        }
    }

    private static void WriteStrings(Utf8JsonWriter json, string name, IEnumerable<string> values)
    {
        json.WriteStartArray(name);
        foreach (var value in values)
        {
            json.WriteStringValue(value);
        }

        json.WriteEndArray();
    }
}
