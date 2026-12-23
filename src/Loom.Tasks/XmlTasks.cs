using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.XPath;
using Loom.Core;
using Microsoft.Extensions.Logging;

namespace Loom.Tasks;

/// <summary>
/// Reads one value from an XML file by XPath into a variable, e.g. the version in
/// <c>Directory.Build.props</c>. The XPath may select an element (its text), an attribute, or
/// compute a value (<c>count(...)</c>, <c>string(...)</c>). Matching more than one node fails, so
/// a second <c>&lt;Version&gt;</c> doesn't go unnoticed; matching none fails unless
/// <see cref="Default"/> is given.
/// </summary>
[TaskDescription("Reads one value from an XML file by XPath into a variable, e.g. the version in Directory.Build.props. Fails when the XPath matches more than one node, or none unless default is given.")]
public sealed class XmlPeekTask : ITask, ISetsVariables
{
    public string Name => "xml-peek";

    /// <summary>The XML file, relative to the working directory. Required.</summary>
    [TaskInput(Required = true, Description = "The XML file, relative to the working directory.")]
    public InputString File { get; init; }

    /// <summary>The XPath of the value, e.g. <c>/Project/PropertyGroup/Version</c> or <c>//add[@key='Mode']/@value</c>. Required.</summary>
    [TaskInput(Name = "xpath", Required = true, Description = "The XPath of the value, e.g. /Project/PropertyGroup/Version or //add[@key='Mode']/@value.")]
    public InputString XPath { get; init; }

    /// <summary><c>prefix=uri</c> items, for an XPath into a file that uses XML namespaces.</summary>
    [TaskInput(Description = "prefix=uri items, for an XPath into a file that uses XML namespaces; the XPath then uses the prefix, even for a default namespace.")]
    public IReadOnlyList<InputString>? Namespaces { get; init; }

    /// <summary>The variable to store the value in. Required. If it's a secret, the value isn't logged.</summary>
    [TaskInput(Required = true, Description = "The variable to store the value in. If it is a secret, the value isn't logged.")]
    public InputString Variable { get; init; }

    /// <summary>The value to use when the XPath matches nothing; may be empty. Without it, no match fails the step.</summary>
    [TaskInput(Description = "The value to use when the XPath matches nothing; it may be empty. Without it, no match fails the step.")]
    public InputString Default { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "file", "xpath", "namespaces", "variable", "default");
        var file = options.GetRequired("file", File);
        var xpath = options.GetRequired("xpath", XPath);
        var variable = options.GetRequired("variable", Variable);
        var namespaces = options.GetList("namespaces", Namespaces);
        var fallback = XmlFile.GetAllowingEmpty(context, options, "default", Default);

        var document = (await XmlFile.LoadAsync(context, file, cancellationToken).ConfigureAwait(false)).Document;
        var resolver = XmlFile.Namespaces(context, document, namespaces);

        XPathExpression expression;
        object result;
        try
        {
            expression = XPathExpression.Compile(xpath, resolver);
            result = document.CreateNavigator()!.Evaluate(expression);
        }
        catch (XPathException ex)
        {
            throw XmlFile.BadXPath(context, xpath, ex);
        }

        string? value;
        switch (result)
        {
            case XPathNodeIterator nodes:
                value = null;
                if (nodes.MoveNext())
                {
                    value = nodes.Current!.Value;
                    if (nodes.MoveNext())
                    {
                        var count = 2;
                        while (nodes.MoveNext())
                        {
                            count++;
                        }

                        throw new LoomTaskException(
                            $"Step '{context.DisplayName}': '{xpath}' matches {count} nodes in '{file}'; make it match one, e.g. ({xpath})[1].");
                    }
                }

                break;
            case double number:
                value = XmlConvert.ToString(number);
                break;
            case bool flag:
                value = flag ? "true" : "false";
                break;
            default:
                value = Convert.ToString(result, CultureInfo.InvariantCulture);
                break;
        }

        if (value is null)
        {
            value = fallback ?? throw new LoomTaskException(
                $"Step '{context.DisplayName}': '{xpath}' matches nothing in '{file}'. Give 'default' to use a value instead.");
            context.Workflow.Logger.LogInformation("'{XPath}' matches nothing in '{File}'; using the default", xpath, file);
        }
        else if (context.Workflow.IsSecret(variable))
        {
            context.Workflow.Logger.LogInformation("Read '{XPath}' from '{File}' into {Variable}", xpath, file, variable);
        }
        else
        {
            context.Workflow.Logger.LogInformation("Read '{XPath}' from '{File}': {Value}", xpath, file, value);
        }

        context.Workflow.Variables[variable] = value;
    }

    /// <summary>The variable named by <c>variable</c>.</summary>
    public IEnumerable<string> VariablesSet(IReadOnlyDictionary<string, string> inputs)
    {
        var variable = Variable.IsSet ? Variable.Template : inputs.GetValueOrDefault("variable");
        return string.IsNullOrWhiteSpace(variable) ? [] : [variable];
    }
}

/// <summary>
/// Sets the value of every node an XPath matches in an XML file, e.g. a version in a
/// <c>.csproj</c> or a setting in <c>web.config</c>. An element's content is replaced by the
/// text; an attribute or text node gets it as its value. The file keeps its whitespace, line
/// endings, encoding and byte order mark. By default it fails when nothing matches.
/// </summary>
[TaskDescription("Sets the value of every node an XPath matches in an XML file, e.g. a version in a .csproj or a setting in web.config, keeping the file's layout and encoding. By default it fails when nothing matches.")]
public sealed class XmlPokeTask : ITask
{
    public string Name => "xml-poke";

    /// <summary>The XML file, relative to the working directory. Required.</summary>
    [TaskInput(Required = true, Description = "The XML file, relative to the working directory.")]
    public InputString File { get; init; }

    /// <summary>The XPath of the nodes to set, e.g. <c>/Project/PropertyGroup/Version</c>. Required.</summary>
    [TaskInput(Name = "xpath", Required = true, Description = "The XPath of the nodes to set, e.g. /Project/PropertyGroup/Version or //add[@key='Mode']/@value.")]
    public InputString XPath { get; init; }

    /// <summary><c>prefix=uri</c> items, for an XPath into a file that uses XML namespaces.</summary>
    [TaskInput(Description = "prefix=uri items, for an XPath into a file that uses XML namespaces; the XPath then uses the prefix, even for a default namespace.")]
    public IReadOnlyList<InputString>? Namespaces { get; init; }

    /// <summary>The value to set. Must be given, but may be empty, which empties the nodes.</summary>
    [TaskInput(Description = "The value to set. Must be given, but may be empty, which empties the nodes. An element's content is replaced by it as text.")]
    public InputString Value { get; init; }

    /// <summary>Fail when the XPath matches nothing. Defaults to true.</summary>
    [TaskInput(Description = "Fail when the XPath matches nothing. Defaults to true.")]
    public bool? FailIfNotFound { get; init; }

    public async Task ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var options = new TaskOptions(context, "file", "xpath", "namespaces", "value", "failIfNotFound");
        var file = options.GetRequired("file", File);
        var xpath = options.GetRequired("xpath", XPath);
        var namespaces = options.GetList("namespaces", Namespaces);
        var value = XmlFile.GetAllowingEmpty(context, options, "value", Value)
            ?? throw new LoomTaskException($"Step '{context.DisplayName}' is missing required input 'value' (an empty value empties the nodes).");

        var loaded = await XmlFile.LoadAsync(context, file, cancellationToken).ConfigureAwait(false);
        var resolver = XmlFile.Namespaces(context, loaded.Document, namespaces);

        XmlNodeList nodes;
        try
        {
            nodes = loaded.Document.SelectNodes(xpath, resolver)!;
        }
        catch (XPathException ex)
        {
            throw XmlFile.BadXPath(context, xpath, ex);
        }

        if (nodes.Count == 0)
        {
            if (options.GetBool("failIfNotFound", FailIfNotFound, defaultValue: true))
            {
                throw new LoomTaskException($"Step '{context.DisplayName}': '{xpath}' matches nothing in '{file}'.");
            }

            context.Workflow.Logger.LogInformation("'{XPath}' matches nothing in '{File}'; left unchanged", xpath, file);
            return;
        }

        foreach (XmlNode node in nodes)
        {
            switch (node)
            {
                case XmlElement element:
                    element.InnerText = value;
                    break;
                case XmlDocument:
                    throw new LoomTaskException($"Step '{context.DisplayName}': '{xpath}' matches the whole document; match an element or attribute.");
                default:
                    node.Value = value;
                    break;
            }
        }

        await XmlFile.SaveAsync(loaded, cancellationToken).ConfigureAwait(false);
        context.Workflow.Logger.LogInformation("Set {Count} node(s) matching '{XPath}' in '{File}'", nodes.Count, xpath, file);
    }
}

/// <summary>Loading and saving for the XML tasks, keeping a file's layout and encoding.</summary>
internal static class XmlFile
{
    public sealed record Loaded(string Path, XmlDocument Document, Encoding Encoding, bool CrLf, bool HasDeclaration);

    public static async Task<Loaded> LoadAsync(StepContext context, string file, CancellationToken cancellationToken)
    {
        var path = FilePaths.Resolve(context, file);
        if (!System.IO.File.Exists(path))
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': XML file '{file}' doesn't exist.");
        }

        var bytes = await System.IO.File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);

        // No DTDs: a file can't make the task fetch a URL or expand entities.
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(bytes), settings);
            document.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new LoomTaskException($"Step '{context.DisplayName}': '{file}' isn't valid XML: {ex.Message}", ex);
        }

        var declaration = document.FirstChild as XmlDeclaration;
        var encoding = EncodingOf(bytes, declaration);

        // The parser turns CRLF into LF, so remember which the file used to write it back the same way.
        var crlf = encoding.GetString(bytes).Contains("\r\n", StringComparison.Ordinal);
        return new Loaded(path, document, encoding, crlf, declaration is not null);
    }

    public static async Task SaveAsync(Loaded loaded, CancellationToken cancellationToken)
    {
        var settings = new XmlWriterSettings
        {
            Encoding = loaded.Encoding,
            OmitXmlDeclaration = !loaded.HasDeclaration,
            Indent = false,
            NewLineChars = loaded.CrLf ? "\r\n" : "\n",
            NewLineHandling = loaded.CrLf ? NewLineHandling.Replace : NewLineHandling.None,
        };

        // Written in memory first, so a failure never leaves a half-written file.
        using var buffer = new MemoryStream();
        using (var writer = XmlWriter.Create(buffer, settings))
        {
            loaded.Document.Save(writer);
        }

        await System.IO.File.WriteAllBytesAsync(loaded.Path, buffer.ToArray(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// An option that may be set to an empty value, unlike <see cref="TaskOptions.GetOptional"/>,
    /// which treats empty as unset. Null only when it isn't given at all.
    /// </summary>
    public static string? GetAllowingEmpty(StepContext context, TaskOptions options, string name, InputString property)
    {
        if (options.GetOptional(name, property) is { } value)
        {
            return value;
        }

        if (property.Template is not null)
        {
            return VariableExpander.Expand(property.Template, context.Workflow.Variables);
        }

        return context.Inputs.TryGetValue(name, out var input) ? input : null;
    }

    public static XmlNamespaceManager Namespaces(StepContext context, XmlDocument document, IReadOnlyList<string> items)
    {
        var manager = new XmlNamespaceManager(document.NameTable);
        foreach (var item in items)
        {
            var separator = item.IndexOf('=');
            if (separator <= 0 || separator == item.Length - 1)
            {
                throw new LoomTaskException($"Step '{context.DisplayName}': 'namespaces' expects prefix=uri items, got '{item}'.");
            }

            manager.AddNamespace(item[..separator].Trim(), item[(separator + 1)..].Trim());
        }

        return manager;
    }

    public static LoomTaskException BadXPath(StepContext context, string xpath, XPathException ex) =>
        new($"Step '{context.DisplayName}': '{xpath}' isn't a usable XPath: {ex.Message}", ex);

    private static Encoding EncodingOf(byte[] bytes, XmlDeclaration? declaration)
    {
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        }

        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        }

        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
        }

        var name = declaration?.Encoding;
        return string.IsNullOrEmpty(name) || name.Equals("utf-8", StringComparison.OrdinalIgnoreCase)
            ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
            : Encoding.GetEncoding(name);
    }
}
