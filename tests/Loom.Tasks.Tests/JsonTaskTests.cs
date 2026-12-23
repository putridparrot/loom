using System.Text;
using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class JsonTaskTests : IDisposable
{
    private const string AppSettings = """
        {
          // Comments and trailing commas are kept.
          "Logging": {
            "LogLevel": {
              "Default": "Information",
              "Microsoft.AspNetCore": "Warning",
            }
          },
          "Port": 8080,
          "Enabled": true,
          "Optional": null,
          "Hosts": [ "a.example", "b.example" ],
          "Name": "caf\u00e9"
        }

        """;

    private readonly string _root = Directory.CreateTempSubdirectory("loom-json-tests-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Theory]
    [InlineData("Logging.LogLevel.Default", "Information")]
    [InlineData("$.Logging.LogLevel.Default", "Information")]
    [InlineData("Logging.LogLevel['Microsoft.AspNetCore']", "Warning")]
    [InlineData("Logging[\"LogLevel\"].Default", "Information")]
    [InlineData("Hosts[1]", "b.example")]
    [InlineData("Port", "8080")]
    [InlineData("Enabled", "true")]
    [InlineData("Optional", "null")]
    [InlineData("Name", "café")]
    [InlineData("Hosts", "[ \"a.example\", \"b.example\" ]")]
    [InlineData("logging.loglevel.default", "Information")]
    public async Task Peek_ReadsAValue(string path, string expected)
    {
        Write("appsettings.json", AppSettings);
        var context = NewContext();

        await new JsonPeekTask { File = "appsettings.json", Path = path, Variable = "result" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(expected, context.Workflow.Variables["result"]);
    }

    [Fact]
    public async Task Peek_ReadsFromJsonStyleInputs()
    {
        Write("package.json", """{ "name": "app", "version": "1.2.3" }""");
        var context = NewContext(new() { ["file"] = "package.json", ["path"] = "version", ["variable"] = "version" });

        await new JsonPeekTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("1.2.3", context.Workflow.Variables["version"]);
    }

    [Fact]
    public async Task Peek_PrefersAnExactKeyOverOneDifferingInCase()
    {
        Write("a.json", """{ "key": 1, "Key": 2 }""");
        var context = NewContext();

        await new JsonPeekTask { File = "a.json", Path = "Key", Variable = "v" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("2", context.Workflow.Variables["v"]);
    }

    [Fact]
    public async Task Peek_FailsWhenKeysDifferOnlyInCaseAndNoneIsExact()
    {
        Write("a.json", """{ "key": 1, "Key": 2 }""");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new JsonPeekTask { File = "a.json", Path = "KEY", Variable = "v" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("ambiguous", ex.Message);
    }

    [Theory]
    [InlineData("Missing")]
    [InlineData("Logging.Missing")]
    [InlineData("Hosts[5]")]
    [InlineData("Port.Inner")]
    [InlineData("Logging[0]")]
    public async Task Peek_FailsWhenNothingMatches(string path)
    {
        Write("appsettings.json", AppSettings);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new JsonPeekTask { File = "appsettings.json", Path = path, Variable = "v" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("matches nothing", ex.Message);
    }

    [Fact]
    public async Task Peek_UsesTheDefaultWhenNothingMatches()
    {
        Write("appsettings.json", AppSettings);
        var context = NewContext(new() { ["file"] = "appsettings.json", ["path"] = "Missing", ["variable"] = "v", ["default"] = "" });

        await new JsonPeekTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("", context.Workflow.Variables["v"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a..b")]
    [InlineData("a[x]")]
    [InlineData("a['b]")]
    [InlineData("$a")]
    public async Task Peek_RejectsAnUnusablePath(string path)
    {
        Write("a.json", "{}");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new JsonPeekTask().ExecuteAsync(NewContext(new() { ["file"] = "a.json", ["path"] = path, ["variable"] = "v" }), CancellationToken.None));

        Assert.True(ex.Message.Contains("isn't a usable JSON path") || ex.Message.Contains("missing required input 'path'"), ex.Message);
    }

    [Fact]
    public async Task Peek_RejectsInvalidJson()
    {
        Write("bad.json", """{ "a": 1 """);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new JsonPeekTask { File = "bad.json", Path = "a", Variable = "v" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("isn't valid JSON", ex.Message);
    }

    [Fact]
    public void Peek_DeclaresItsVariable()
    {
        Assert.Equal(["version"], new JsonPeekTask { Variable = "version" }.VariablesSet(new Dictionary<string, string>()));
        Assert.Equal(["v"], new JsonPeekTask().VariablesSet(new Dictionary<string, string> { ["variable"] = "v" }));
    }

    [Fact]
    public async Task Poke_ChangesOnlyTheValueAndKeepsCommentsAndLayout()
    {
        Write("appsettings.json", AppSettings);
        var context = NewContext();
        context.Workflow.Variables["level"] = "Debug";

        await new JsonPokeTask { File = "appsettings.json", Path = "Logging.LogLevel.Default", Value = "$(level)" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(AppSettings.Replace("\"Information\"", "\"Debug\""), Read("appsettings.json"));
    }

    [Fact]
    public async Task Poke_KeepsANumberANumber()
    {
        Write("appsettings.json", AppSettings);

        await new JsonPokeTask { File = "appsettings.json", Path = "Port", Value = "9090" }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal(AppSettings.Replace("8080", "9090"), Read("appsettings.json"));
    }

    [Fact]
    public async Task Poke_KeepsABooleanABoolean()
    {
        Write("appsettings.json", AppSettings);

        await new JsonPokeTask { File = "appsettings.json", Path = "Enabled", Value = "False" }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal(AppSettings.Replace("\"Enabled\": true", "\"Enabled\": false"), Read("appsettings.json"));
    }

    [Fact]
    public async Task Poke_WritesTextOverANumberAsAString()
    {
        Write("appsettings.json", AppSettings);

        await new JsonPokeTask { File = "appsettings.json", Path = "Port", Value = "auto" }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Contains("\"Port\": \"auto\",", Read("appsettings.json"));
    }

    [Fact]
    public async Task Poke_ReplacesAnArrayWithJson()
    {
        Write("appsettings.json", AppSettings);

        await new JsonPokeTask { File = "appsettings.json", Path = "Hosts", Value = """["c.example"]""", AsJson = true }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal(AppSettings.Replace("""[ "a.example", "b.example" ]""", """["c.example"]"""), Read("appsettings.json"));
    }

    [Fact]
    public async Task Poke_RejectsInvalidJsonWithAsJson()
    {
        Write("appsettings.json", AppSettings);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new JsonPokeTask { File = "appsettings.json", Path = "Port", Value = "{oops", AsJson = true }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("isn't valid JSON", ex.Message);
        Assert.Equal(AppSettings, Read("appsettings.json"));
    }

    [Fact]
    public async Task Poke_EscapesAString()
    {
        Write("a.json", """{ "text": "x" }""");
        var context = NewContext();

        await new JsonPokeTask { File = "a.json", Path = "text", Value = "say \"hi\"\n£" }.ExecuteAsync(context, CancellationToken.None);
        await new JsonPeekTask { File = "a.json", Path = "text", Variable = "text" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("""{ "text": "say \"hi\"\n£" }""", Read("a.json"));
        Assert.Equal("say \"hi\"\n£", context.Workflow.Variables["text"]);
    }

    [Fact]
    public async Task Poke_ReplacesAStringThatContainsEscapes()
    {
        Write("a.json", """{ "text": "a\"b\u00e9", "next": 1 }""");

        await new JsonPokeTask { File = "a.json", Path = "text", Value = "plain" }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal("""{ "text": "plain", "next": 1 }""", Read("a.json"));
    }

    [Fact]
    public async Task Poke_KeepsAByteOrderMarkAndCrLf()
    {
        var path = Path.Combine(_root, "a.json");
        var original = "{\r\n  \"version\": \"1.0.0\"\r\n}\r\n";
        await File.WriteAllTextAsync(path, original, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        await new JsonPokeTask { File = "a.json", Path = "version", Value = "1.1.0" }.ExecuteAsync(NewContext(), CancellationToken.None);

        var bytes = await File.ReadAllBytesAsync(path);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal(original.Replace("1.0.0", "1.1.0"), Encoding.UTF8.GetString(bytes[3..]));
    }

    [Fact]
    public async Task Poke_EmptiesAStringWithAnEmptyValueFromJsonStyleInputs()
    {
        Write("a.json", """{ "text": "x" }""");

        await new JsonPokeTask().ExecuteAsync(NewContext(new() { ["file"] = "a.json", ["path"] = "text", ["value"] = "" }), CancellationToken.None);

        Assert.Equal("""{ "text": "" }""", Read("a.json"));
    }

    [Fact]
    public async Task Poke_RequiresAValue()
    {
        Write("a.json", """{ "text": "x" }""");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new JsonPokeTask { File = "a.json", Path = "text" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("'value'", ex.Message);
    }

    [Fact]
    public async Task Poke_FailsWhenNothingMatches()
    {
        Write("appsettings.json", AppSettings);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new JsonPokeTask { File = "appsettings.json", Path = "Missing", Value = "x" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("matches nothing", ex.Message);
    }

    [Fact]
    public async Task Poke_CanAllowNoMatch()
    {
        Write("appsettings.json", AppSettings);

        await new JsonPokeTask { File = "appsettings.json", Path = "Missing", Value = "x", FailIfNotFound = false }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal(AppSettings, Read("appsettings.json"));
    }

    [Fact]
    public async Task Poke_FailsForAMissingFile()
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new JsonPokeTask { File = "nope.json", Path = "a", Value = "x" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("doesn't exist", ex.Message);
    }

    private void Write(string relative, string content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine(_root, relative));

    private StepContext NewContext(Dictionary<string, string>? inputs = null) => new()
    {
        Workflow = new WorkflowContext { WorkingDirectory = _root, Logger = NullLogger.Instance },
        DisplayName = "json",
        Inputs = inputs ?? [],
    };
}
