using System.Text;
using Loom.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace Loom.Tasks.Tests;

public class XmlTaskTests : IDisposable
{
    private const string Props = """
        <Project>
          <PropertyGroup>
            <Version>1.2.3</Version>
            <Authors>Someone</Authors>
          </PropertyGroup>
        </Project>

        """;

    private readonly string _root = Directory.CreateTempSubdirectory("loom-xml-tests-").FullName;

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

    [Fact]
    public async Task Peek_ReadsAnElementIntoAVariable()
    {
        Write("Directory.Build.props", Props);
        var context = NewContext();

        await new XmlPeekTask { File = "Directory.Build.props", XPath = "/Project/PropertyGroup/Version", Variable = "version" }
            .ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("1.2.3", context.Workflow.Variables["version"]);
    }

    [Fact]
    public async Task Peek_ReadsAnAttributeFromJsonStyleInputs()
    {
        Write("web.config", """<configuration><appSettings><add key="Mode" value="Debug" /></appSettings></configuration>""");
        var context = NewContext(new()
        {
            ["file"] = "web.config",
            ["xpath"] = "//add[@key='Mode']/@value",
            ["variable"] = "mode",
        });

        await new XmlPeekTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("Debug", context.Workflow.Variables["mode"]);
    }

    [Theory]
    [InlineData("count(/Project/PropertyGroup/*)", "2")]
    [InlineData("boolean(/Project/PropertyGroup/Version)", "true")]
    [InlineData("concat('v', /Project/PropertyGroup/Version)", "v1.2.3")]
    public async Task Peek_ReadsAComputedValue(string xpath, string expected)
    {
        Write("p.props", Props);
        var context = NewContext();

        await new XmlPeekTask { File = "p.props", XPath = xpath, Variable = "result" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(expected, context.Workflow.Variables["result"]);
    }

    [Fact]
    public async Task Peek_UsesNamespaces()
    {
        Write("old.csproj", """<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003"><PropertyGroup><Version>4.5.6</Version></PropertyGroup></Project>""");
        var context = NewContext();

        await new XmlPeekTask
        {
            File = "old.csproj",
            XPath = "/m:Project/m:PropertyGroup/m:Version",
            Namespaces = ["m=http://schemas.microsoft.com/developer/msbuild/2003"],
            Variable = "version",
        }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("4.5.6", context.Workflow.Variables["version"]);
    }

    [Fact]
    public async Task Peek_FailsWhenMoreThanOneNodeMatches()
    {
        Write("p.props", "<Project><PropertyGroup><Version>1</Version></PropertyGroup><PropertyGroup><Version>2</Version></PropertyGroup></Project>");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new XmlPeekTask { File = "p.props", XPath = "//Version", Variable = "v" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("matches 2 nodes", ex.Message);
    }

    [Fact]
    public async Task Peek_FailsWhenNothingMatches()
    {
        Write("p.props", Props);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new XmlPeekTask { File = "p.props", XPath = "//Missing", Variable = "v" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("matches nothing", ex.Message);
    }

    [Fact]
    public async Task Peek_UsesTheDefaultWhenNothingMatches()
    {
        Write("p.props", Props);
        var context = NewContext();

        await new XmlPeekTask { File = "p.props", XPath = "//Missing", Variable = "v", Default = "0.0.0" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("0.0.0", context.Workflow.Variables["v"]);
    }

    [Fact]
    public async Task Peek_AcceptsAnEmptyDefaultFromJsonStyleInputs()
    {
        Write("p.props", Props);
        var context = NewContext(new() { ["file"] = "p.props", ["xpath"] = "//Missing", ["variable"] = "v", ["default"] = "" });

        await new XmlPeekTask().ExecuteAsync(context, CancellationToken.None);

        Assert.Equal("", context.Workflow.Variables["v"]);
    }

    [Fact]
    public async Task Peek_RejectsAnInvalidXPath()
    {
        Write("p.props", Props);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new XmlPeekTask { File = "p.props", XPath = "/Project[", Variable = "v" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("isn't a usable XPath", ex.Message);
    }

    [Fact]
    public async Task Peek_RejectsADtd()
    {
        Write("evil.xml", """<?xml version="1.0"?><!DOCTYPE r [<!ENTITY e "boom">]><r>&e;</r>""");

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new XmlPeekTask { File = "evil.xml", XPath = "/r", Variable = "v" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("isn't valid XML", ex.Message);
    }

    [Fact]
    public async Task Peek_FailsForAMissingFile()
    {
        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new XmlPeekTask { File = "nope.xml", XPath = "/r", Variable = "v" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("doesn't exist", ex.Message);
    }

    [Fact]
    public void Peek_DeclaresItsVariable()
    {
        Assert.Equal(["version"], new XmlPeekTask { Variable = "version" }.VariablesSet(new Dictionary<string, string>()));
        Assert.Equal(["v"], new XmlPeekTask().VariablesSet(new Dictionary<string, string> { ["variable"] = "v" }));
    }

    [Fact]
    public async Task Poke_SetsAnElementAndKeepsTheRestOfTheFile()
    {
        Write("p.props", Props);
        var context = NewContext();
        context.Workflow.Variables["version"] = "2.0.0";

        await new XmlPokeTask { File = "p.props", XPath = "/Project/PropertyGroup/Version", Value = "$(version)" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(Props.Replace("1.2.3", "2.0.0"), Read("p.props"));
    }

    [Fact]
    public async Task Poke_SetsEveryMatchingAttribute()
    {
        const string config = """
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <appSettings>
                <add key="Mode" value="Debug" />
                <add key="Mode" value="Debug" />
                <add key="Other" value="x" />
              </appSettings>
            </configuration>
            """;
        Write("web.config", config);

        await new XmlPokeTask { File = "web.config", XPath = "//add[@key='Mode']/@value", Value = "Release" }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal(config.Replace("\"Debug\"", "\"Release\""), Read("web.config"));
    }

    [Fact]
    public async Task Poke_KeepsCrLfAndAByteOrderMark()
    {
        var path = Path.Combine(_root, "app.csproj");
        var original = "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <PropertyGroup>\r\n    <Version>1.0.0</Version>\r\n  </PropertyGroup>\r\n</Project>\r\n";
        await File.WriteAllTextAsync(path, original, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        await new XmlPokeTask { File = "app.csproj", XPath = "//Version", Value = "1.1.0" }.ExecuteAsync(NewContext(), CancellationToken.None);

        var bytes = await File.ReadAllBytesAsync(path);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal(original.Replace("1.0.0", "1.1.0"), Encoding.UTF8.GetString(bytes[3..]));
    }

    [Fact]
    public async Task Poke_KeepsAFileWithoutAByteOrderMarkWithoutOne()
    {
        Write("p.props", Props);

        await new XmlPokeTask { File = "p.props", XPath = "//Version", Value = "9" }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal((byte)'<', (await File.ReadAllBytesAsync(Path.Combine(_root, "p.props")))[0]);
    }

    [Fact]
    public async Task Poke_EscapesTheValue()
    {
        Write("p.props", Props);
        var context = NewContext();

        await new XmlPokeTask { File = "p.props", XPath = "//Authors", Value = "Tom & <Jerry>" }.ExecuteAsync(context, CancellationToken.None);
        await new XmlPeekTask { File = "p.props", XPath = "//Authors", Variable = "authors" }.ExecuteAsync(context, CancellationToken.None);

        Assert.Contains("Tom &amp; &lt;Jerry&gt;", Read("p.props"));
        Assert.Equal("Tom & <Jerry>", context.Workflow.Variables["authors"]);
    }

    [Fact]
    public async Task Poke_EmptiesANodeWithAnEmptyValueFromJsonStyleInputs()
    {
        Write("p.props", Props);

        await new XmlPokeTask().ExecuteAsync(NewContext(new() { ["file"] = "p.props", ["xpath"] = "//Authors", ["value"] = "" }), CancellationToken.None);

        Assert.Contains("<Authors></Authors>", Read("p.props"));
    }

    [Fact]
    public async Task Poke_RequiresAValue()
    {
        Write("p.props", Props);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new XmlPokeTask { File = "p.props", XPath = "//Version" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("'value'", ex.Message);
    }

    [Fact]
    public async Task Poke_FailsWhenNothingMatches()
    {
        Write("p.props", Props);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new XmlPokeTask { File = "p.props", XPath = "//Missing", Value = "x" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("matches nothing", ex.Message);
    }

    [Fact]
    public async Task Poke_CanAllowNoMatch()
    {
        Write("p.props", Props);

        await new XmlPokeTask { File = "p.props", XPath = "//Missing", Value = "x", FailIfNotFound = false }.ExecuteAsync(NewContext(), CancellationToken.None);

        Assert.Equal(Props, Read("p.props"));
    }

    [Fact]
    public async Task Poke_RejectsAnXPathThatIsNotANodeSet()
    {
        Write("p.props", Props);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new XmlPokeTask { File = "p.props", XPath = "count(//Version)", Value = "x" }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("isn't a usable XPath", ex.Message);
    }

    [Fact]
    public async Task Poke_RejectsAMalformedNamespace()
    {
        Write("p.props", Props);

        var ex = await Assert.ThrowsAsync<LoomTaskException>(() =>
            new XmlPokeTask { File = "p.props", XPath = "//Version", Value = "x", Namespaces = ["nope"] }.ExecuteAsync(NewContext(), CancellationToken.None));

        Assert.Contains("prefix=uri", ex.Message);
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
        DisplayName = "xml",
        Inputs = inputs ?? [],
    };
}
