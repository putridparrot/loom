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
    /// default isn't included.
    /// </summary>
    internal string ListJson()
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
            foreach (var target in _targets.Values)
            {
                json.WriteStartObject();
                json.WriteString("name", target.Name);
                WriteStringOrNull(json, "description", target.DescriptionText);
                json.WriteBoolean("default", string.Equals(target.Name, defaultName, StringComparison.OrdinalIgnoreCase));
                WriteStrings(json, "dependsOn", target.Dependencies);
                WriteStrings(json, "requires", target.RequiredParameters);
                WriteStrings(json, "exclusive", target.ExclusiveResources);
                json.WriteBoolean("confirm", target.ConfirmationMessage is not null);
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
