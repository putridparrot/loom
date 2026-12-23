using System.Text;
using System.Text.Json;

namespace Loom.Core;

/// <summary>
/// Reads variable values from a file, so a secret needn't be typed on the command line where shell
/// history and process listings keep it. A <c>.json</c> file holds one object of names and values
/// (strings, numbers or true/false; nested objects give names joined with <c>:</c>, as .NET
/// configuration does); any other file is read as <c>.env</c> lines: <c>name=value</c>, with
/// <c>#</c> comments, an optional leading <c>export</c>, and values optionally in quotes.
/// </summary>
public static class VariablesFile
{
    /// <summary>Reads <paramref name="path"/>, failing with a <see cref="LoomException"/> if it is missing or malformed.</summary>
    public static Dictionary<string, string> Load(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new LoomException($"Can't read the variables file '{path}': {ex.Message}");
        }

        return string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase)
            ? ParseJson(text, $"the variables file '{path}'")
            : ParseDotEnv(text, path);
    }

    /// <summary>Reads a JSON object of values, as user-secrets' <c>secrets.json</c> holds; <paramref name="source"/> names it in errors.</summary>
    internal static Dictionary<string, string> ParseJson(string text, string source)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            throw new LoomException($"Can't read {source}: {ex.Message}");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new LoomException($"Can't read {source}: it must hold a JSON object of names and values.");
            }

            Flatten(document.RootElement, prefix: null, values, source);
        }

        return values;
    }

    private static void Flatten(JsonElement element, string? prefix, Dictionary<string, string> values, string source)
    {
        foreach (var property in element.EnumerateObject())
        {
            var name = prefix is null ? property.Name : $"{prefix}:{property.Name}";
            switch (property.Value.ValueKind)
            {
                case JsonValueKind.Object:
                    Flatten(property.Value, name, values, source);
                    break;
                case JsonValueKind.String:
                    values[name] = property.Value.GetString()!;
                    break;
                case JsonValueKind.Number:
                    values[name] = property.Value.GetRawText();
                    break;
                case JsonValueKind.True:
                case JsonValueKind.False:
                    values[name] = property.Value.ValueKind == JsonValueKind.True ? "true" : "false";
                    break;
                default:
                    throw new LoomException($"Can't read {source}: '{name}' is {property.Value.ValueKind.ToString().ToLowerInvariant()}; give a string, number or true/false.");
            }
        }
    }

    internal static Dictionary<string, string> ParseDotEnv(string text, string path)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            if (line.StartsWith("export ", StringComparison.Ordinal))
            {
                line = line["export ".Length..].TrimStart();
            }

            var separator = line.IndexOf('=');
            if (separator <= 0)
            {
                throw new LoomException($"{path}({index + 1}): expected 'name=value', got '{line}'.");
            }

            var name = line[..separator].Trim();
            values[name] = DotEnvValue(line[(separator + 1)..].Trim(), path, index + 1);
        }

        return values;
    }

    private static string DotEnvValue(string raw, string path, int lineNumber)
    {
        if (raw.Length == 0 || (raw[0] != '"' && raw[0] != '\''))
        {
            // Unquoted: a " #" starts a comment, as in most .env readers.
            var comment = raw.IndexOf(" #", StringComparison.Ordinal);
            return comment < 0 ? raw : raw[..comment].TrimEnd();
        }

        var quote = raw[0];
        var value = new StringBuilder();
        for (var i = 1; i < raw.Length; i++)
        {
            var c = raw[i];
            if (c == quote)
            {
                var rest = raw[(i + 1)..].TrimStart();
                if (rest.Length > 0 && rest[0] != '#')
                {
                    throw new LoomException($"{path}({lineNumber}): unexpected '{rest}' after the closing quote.");
                }

                return value.ToString();
            }

            // Only double quotes have escapes; single quotes keep everything as written.
            if (c == '\\' && quote == '"' && i + 1 < raw.Length)
            {
                i++;
                value.Append(raw[i] switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    var other => other,
                });
                continue;
            }

            value.Append(c);
        }

        throw new LoomException($"{path}({lineNumber}): the value has no closing {quote}.");
    }
}
