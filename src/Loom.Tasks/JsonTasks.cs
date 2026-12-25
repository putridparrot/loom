using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Reads one value from a JSON file into a variable, e.g. the version in <c>package.json</c> or a
/// setting in <c>appsettings.json</c>. A string is stored without its quotes; anything else
/// (a number, <c>true</c>, <c>null</c>, an object or array) as its JSON text. Matching nothing
/// fails unless <see cref="Default"/> is given.
/// </summary>
[TaskDescription("Reads one value from a JSON file into a variable, e.g. the version in package.json or a setting in appsettings.json. Fails when the path matches nothing, unless default is given.")]
public sealed class JsonPeekTask : ITask, ISetsVariables
{
    public string Name => "json-peek";

    /// <summary>The JSON file, relative to the working directory. Required.</summary>
    [TaskInput(Required = true, Description = "The JSON file, relative to the working directory. Comments and trailing commas are allowed.")]
    public InputString File { get; init; }

    /// <summary>The path of the value, e.g. <c>version</c>, <c>Logging.LogLevel.Default</c>, <c>items[0].name</c> or <c>['key.with.dots']</c>. Required.</summary>
    [TaskInput(Required = true, Description = "The path of the value, e.g. version, Logging.LogLevel.Default, items[0].name or ['key.with.dots']. A key differing only in case matches when there's no exact one.")]
    public InputString Path { get; init; }

    /// <summary>The variable to store the value in. Required. If it's a secret, the value isn't logged.</summary>
    [TaskInput(Required = true, Description = "The variable to store the value in. If it is a secret, the value isn't logged.")]
    public InputString Variable { get; init; }

    /// <summary>The value to use when the path matches nothing; may be empty. Without it, no match fails the step.</summary>
    [TaskInput(Description = "The value to use when the path matches nothing; it may be empty. Without it, no match fails the step.")]
    public InputString Default { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "file", "path", "variable", "default");
        var file = options.GetRequired("file", File);
        var path = options.GetRequired("path", Path);
        var variable = options.GetRequired("variable", Variable);
        var fallback = options.GetAllowingEmpty(context, "default", Default);

        var segments = JsonFile.ParsePath(context, path);
        var loaded = await JsonFile.LoadAsync(context, file, cancellationToken).ConfigureAwait(false);
        var match = JsonFile.Locate(context, loaded.Json, segments, path);

        string value;
        if (match is null)
        {
            value = fallback ?? throw new LoomTaskException(
                $"Step '{context.DisplayName}': '{path}' matches nothing in '{file}'. Give 'default' to use a value instead.");
            context.Workflow.Logger.LogInformation("'{Path}' matches nothing in '{File}'; using the default", path, file);
        }
        else
        {
            value = match.Value;
            if (context.Workflow.IsSecret(variable))
            {
                context.Workflow.Logger.LogInformation("Read '{Path}' from '{File}' into {Variable}", path, file, variable);
            }
            else
            {
                context.Workflow.Logger.LogInformation("Read '{Path}' from '{File}': {Value}", path, file, value);
            }
        }

        context.Workflow.SetVariable(variable, value);
    }

    /// <summary>The variable named by <c>variable</c>.</summary>
    public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs)
    {
        var variable = Variable.IsSet ? Variable.Template : inputs.GetValueOrDefault("variable");
        return string.IsNullOrWhiteSpace(variable) ? [] : [variable];
    }
}

/// <summary>
/// Sets one value in a JSON file, e.g. the version in <c>package.json</c>. Only the value's own
/// text changes, so comments, indentation and the rest of the file stay as they were. A number
/// or <c>true</c>/<c>false</c> stays one when the new value is one too; otherwise the value is
/// written as a string, unless <see cref="AsJson"/>. By default it fails when nothing matches.
/// </summary>
[TaskDescription("Sets one value in a JSON file, e.g. the version in package.json, changing only that value's text so comments and layout are kept. By default it fails when the path matches nothing.")]
public sealed class JsonPokeTask : ITask
{
    public string Name => "json-poke";

    /// <summary>The JSON file, relative to the working directory. Required.</summary>
    [TaskInput(Required = true, Description = "The JSON file, relative to the working directory. Comments and trailing commas are allowed.")]
    public InputString File { get; init; }

    /// <summary>The path of the value, e.g. <c>version</c> or <c>Logging.LogLevel.Default</c>. Required.</summary>
    [TaskInput(Required = true, Description = "The path of the value, e.g. version, Logging.LogLevel.Default, items[0].name or ['key.with.dots']. A key differing only in case matches when there's no exact one.")]
    public InputString Path { get; init; }

    /// <summary>The value to set. Must be given, but may be empty.</summary>
    [TaskInput(Description = "The value to set; it may be empty. Written as a string, except that a number or true/false stays one when the new value is one too.")]
    public InputString Value { get; init; }

    /// <summary>Write <see cref="Value"/> as JSON (a number, <c>true</c>, <c>null</c>, an object or array) rather than as a string. Defaults to false.</summary>
    [TaskInput(Description = "Write value as JSON (a number, true, null, an object or array) rather than as a string. Defaults to false.")]
    public bool? AsJson { get; init; }

    /// <summary>Fail when the path matches nothing. Defaults to true.</summary>
    [TaskInput(Description = "Fail when the path matches nothing. Defaults to true.")]
    public bool? FailIfNotFound { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "file", "path", "value", "asJson", "failIfNotFound");
        var file = options.GetRequired("file", File);
        var path = options.GetRequired("path", Path);
        var value = options.GetAllowingEmpty(context, "value", Value)
            ?? throw new LoomTaskException($"Step '{context.DisplayName}' is missing required input 'value' (it may be empty).");
        var asJson = options.GetBool("asJson", AsJson);

        var segments = JsonFile.ParsePath(context, path);
        var loaded = await JsonFile.LoadAsync(context, file, cancellationToken).ConfigureAwait(false);
        var match = JsonFile.Locate(context, loaded.Json, segments, path);

        if (match is null)
        {
            if (options.GetBool("failIfNotFound", FailIfNotFound, defaultValue: true))
            {
                throw new LoomTaskException($"Step '{context.DisplayName}': '{path}' matches nothing in '{file}'.");
            }

            context.Workflow.Logger.LogInformation("'{Path}' matches nothing in '{File}'; left unchanged", path, file);
            return;
        }

        var replacement = Encoding.UTF8.GetBytes(Format(context, value, asJson, match.Type));
        var json = loaded.Json;
        var updated = new byte[match.Start + replacement.Length + (json.Length - match.End)];
        json.AsSpan(0, match.Start).CopyTo(updated);
        replacement.CopyTo(updated.AsSpan(match.Start));
        json.AsSpan(match.End).CopyTo(updated.AsSpan(match.Start + replacement.Length));

        await JsonFile.SaveAsync(loaded, updated, context, cancellationToken).ConfigureAwait(false);
        context.Workflow.Logger.LogInformation("Set '{Path}' in '{File}'", path, file);
    }

    private static string Format(StepContext context, string value, bool asJson, JsonTokenType existing)
    {
        if (asJson)
        {
            return JsonFile.IsJson(value, out _)
                ? value.Trim()
                : throw new LoomTaskException($"Step '{context.DisplayName}': 'value' isn't valid JSON, and asJson is true.");
        }

        var trimmed = value.Trim();
        if (existing == JsonTokenType.Number && JsonFile.IsJson(trimmed, out var kind) && kind == JsonValueKind.Number)
        {
            return trimmed;
        }

        if (existing is JsonTokenType.True or JsonTokenType.False
            && (trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("false", StringComparison.OrdinalIgnoreCase)))
        {
            return trimmed.ToLowerInvariant();
        }

        // A config file isn't HTML, so keep non-ASCII text readable rather than \u-escaped.
        return "\"" + JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping) + "\"";
    }
}

/// <summary>Finding a value in a JSON file by path, and writing the file back, for the JSON tasks.</summary>
internal static class JsonFile
{
    private static readonly JsonReaderOptions ReaderOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonDocumentOptions DocumentOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>A file's JSON, without any byte order mark, which is put back on save.</summary>
    public sealed record Loaded(string FullPath, string File, byte[] Json, bool ByteOrderMark);

    /// <summary>A path step: a property name, or an array index when <see cref="Name"/> is null.</summary>
    public readonly record struct Segment(string? Name, int Index);

    /// <summary>Where a value is in the file (<see cref="End"/> is exclusive), and the value as a peek stores it.</summary>
    public sealed record Match(int Start, int End, JsonTokenType Type, string Value);

    public static async Task<Loaded> LoadAsync(StepContext context, string file, CancellationToken cancellationToken)
    {
        var path = FilePaths.Resolve(context, file);
        if (!System.IO.File.Exists(path))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': JSON file '{file}' doesn't exist.");
        }

        var bytes = await System.IO.File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        var bom = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]);
        var json = bom ? bytes[3..] : bytes;
        Validate(context, file, json);
        return new Loaded(path, file, json, bom);
    }

    public static async Task SaveAsync(Loaded loaded, byte[] json, StepContext context, CancellationToken cancellationToken)
    {
        // The edit only replaces one value with valid JSON, but check before writing rather than after.
        Validate(context, loaded.File, json);
        var bytes = loaded.ByteOrderMark ? [0xEF, 0xBB, 0xBF, .. json] : json;
        await System.IO.File.WriteAllBytesAsync(loaded.FullPath, bytes, cancellationToken).ConfigureAwait(false);
    }

    public static bool IsJson(string text, out JsonValueKind kind)
    {
        try
        {
            using var document = JsonDocument.Parse(text, DocumentOptions);
            kind = document.RootElement.ValueKind;
            return true;
        }
        catch (JsonException)
        {
            kind = JsonValueKind.Undefined;
            return false;
        }
    }

    /// <summary>
    /// Parses <c>a.b[0]['c.d']</c>, with an optional leading <c>$</c>. A name runs to the next
    /// <c>.</c> or <c>[</c>; a name containing either goes in quotes in brackets.
    /// </summary>
    public static IReadOnlyList<Segment> ParsePath(StepContext context, string path)
    {
        var text = path.Trim();
        var segments = new List<Segment>();
        var i = 0;

        if (text.StartsWith('$'))
        {
            i = 1;
            if (i < text.Length && text[i] != '.' && text[i] != '[')
            {
                throw Invalid("after '$' comes '.' or '['");
            }
        }
        else if (text.Length > 0 && text[0] != '[')
        {
            segments.Add(new Segment(ReadName(), 0));
        }

        while (i < text.Length)
        {
            if (text[i] == '.')
            {
                i++;
                segments.Add(new Segment(ReadName(), 0));
            }
            else if (text[i] == '[')
            {
                i++;
                if (i < text.Length && text[i] is '\'' or '"')
                {
                    var quote = text[i];
                    var close = text.IndexOf(quote, i + 1);
                    if (close < 0 || close + 1 >= text.Length || text[close + 1] != ']')
                    {
                        throw Invalid($"a quoted name needs a closing {quote}]");
                    }

                    segments.Add(new Segment(text[(i + 1)..close], 0));
                    i = close + 2;
                }
                else
                {
                    var close = text.IndexOf(']', i);
                    if (close < 0 || !int.TryParse(text.AsSpan(i, close - i), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index))
                    {
                        throw Invalid("[ takes an array index, e.g. [0], or a quoted name, e.g. ['a.b']");
                    }

                    segments.Add(new Segment(null, index));
                    i = close + 1;
                }
            }
            else
            {
                throw Invalid($"unexpected '{text[i]}'");
            }
        }

        return segments.Count > 0 ? segments : throw Invalid("it names no value");

        string ReadName()
        {
            var start = i;
            while (i < text.Length && text[i] != '.' && text[i] != '[')
            {
                i++;
            }

            return i > start ? text[start..i] : throw Invalid("a name is empty");
        }

        LoomTaskException Invalid(string reason) =>
            new($"Step '{context.DisplayName}': '{path}' isn't a usable JSON path: {reason}.");
    }

    /// <summary>The value at <paramref name="path"/>, or null when there is none.</summary>
    public static Match? Locate(StepContext context, byte[] json, IReadOnlyList<Segment> path, string pathText)
    {
        var reader = new Utf8JsonReader(json, ReaderOptions);
        reader.Read();

        foreach (var segment in path)
        {
            if (segment.Name is { } name)
            {
                if (reader.TokenType != JsonTokenType.StartObject)
                {
                    return null;
                }

                // An exact key wins; otherwise a single key differing only in case, as ASP.NET Core configuration matches.
                Utf8JsonReader exact = default, folded = default;
                var hasExact = false;
                var foldedCount = 0;
                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    var key = reader.GetString()!;
                    if (!hasExact && key == name)
                    {
                        exact = reader;
                        hasExact = true;
                    }
                    else if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                    {
                        if (foldedCount++ == 0)
                        {
                            folded = reader;
                        }
                    }

                    reader.Read();
                    reader.Skip();
                }

                if (hasExact)
                {
                    reader = exact;
                }
                else if (foldedCount == 1)
                {
                    reader = folded;
                }
                else if (foldedCount > 1)
                {
                    throw new LoomTaskException(
                        $"Step '{context.DisplayName}': '{pathText}' is ambiguous: several keys match '{name}' ignoring case, and none exactly.");
                }
                else
                {
                    return null;
                }

                reader.Read();
            }
            else
            {
                if (reader.TokenType != JsonTokenType.StartArray)
                {
                    return null;
                }

                var found = false;
                for (var index = 0; reader.Read() && reader.TokenType != JsonTokenType.EndArray; index++)
                {
                    if (index == segment.Index)
                    {
                        found = true;
                        break;
                    }

                    reader.Skip();
                }

                if (!found)
                {
                    return null;
                }
            }
        }

        var start = (int)reader.TokenStartIndex;
        var type = reader.TokenType;
        switch (type)
        {
            case JsonTokenType.String:
                // ValueSpan is the text between the quotes, as written (still escaped).
                return new Match(start, start + reader.ValueSpan.Length + 2, type, reader.GetString()!);
            case JsonTokenType.StartObject or JsonTokenType.StartArray:
                reader.Skip();
                var end = (int)reader.TokenStartIndex + 1;
                return new Match(start, end, type, Encoding.UTF8.GetString(json, start, end - start));
            default:
                return new Match(start, start + reader.ValueSpan.Length, type, Encoding.UTF8.GetString(reader.ValueSpan));
        }
    }

    private static void Validate(StepContext context, string file, byte[] json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': '{file}' isn't valid JSON: {ex.Message}", ex);
        }
    }
}
