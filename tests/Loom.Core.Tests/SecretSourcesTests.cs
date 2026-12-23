namespace Loom.Core.Tests;

/// <summary>Values set from a <c>--variables</c> file or .NET user secrets, rather than the command line.</summary>
public sealed class SecretSourcesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("loom-secrets-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string name, string content)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void VariablesFile_Json_ReadsStringsNumbersBooleansAndNestedNames()
    {
        var path = Write("vars.json", """
            {
              // comments are fine
              "token": "abc",
              "retries": 3,
              "publish": true,
              "nuget": { "source": "https://example.org" },
            }
            """);

        var values = VariablesFile.Load(path);

        Assert.Equal("abc", values["token"]);
        Assert.Equal("3", values["retries"]);
        Assert.Equal("true", values["publish"]);
        Assert.Equal("https://example.org", values["nuget:source"]);
    }

    [Theory]
    [InlineData("[1, 2]", "JSON object")]
    [InlineData("{ \"a\": null }", "'a' is null")]
    [InlineData("{ \"a\": [1] }", "'a' is array")]
    [InlineData("{ \"a\": ", "Can't read")]
    public void VariablesFile_Json_RejectsWhatIsntNamesAndValues(string json, string expected)
    {
        var path = Write("bad.json", json);

        Assert.Contains(expected, Assert.Throws<LoomException>(() => VariablesFile.Load(path)).Message);
    }

    [Fact]
    public void VariablesFile_DotEnv_ReadsLinesCommentsExportAndQuotes()
    {
        var path = Write(".env", """
            # a comment
            token=abc123

            export region = eu-west-1
            plain=value # trailing comment
            hash=a#b
            double="two words\nnext \"line\""
            single='keep \n as is'
            empty=
            equals=a=b
            """);

        var values = VariablesFile.Load(path);

        Assert.Equal("abc123", values["token"]);
        Assert.Equal("eu-west-1", values["region"]);
        Assert.Equal("value", values["plain"]);
        Assert.Equal("a#b", values["hash"]);
        Assert.Equal("two words\nnext \"line\"", values["double"]);
        Assert.Equal("keep \\n as is", values["single"]);
        Assert.Equal("", values["empty"]);
        Assert.Equal("a=b", values["equals"]);
        Assert.Equal(8, values.Count);
    }

    [Theory]
    [InlineData("no-equals", "(1): expected 'name=value'")]
    [InlineData("ok=1\n=value", "(2): expected 'name=value'")]
    [InlineData("a=\"open", "no closing \"")]
    [InlineData("a=\"x\" y", "after the closing quote")]
    public void VariablesFile_DotEnv_RejectsMalformedLines(string text, string expected)
    {
        var path = Write("bad.env", text);

        Assert.Contains(expected, Assert.Throws<LoomException>(() => VariablesFile.Load(path)).Message);
    }

    [Fact]
    public void VariablesFile_Missing_IsAnError()
    {
        var path = Path.Combine(_root, "missing.env");

        Assert.Contains("missing.env", Assert.Throws<LoomException>(() => RunArguments.Parse(["--variables", path])).Message);
    }

    [Fact]
    public void Parse_Variables_SetWinsWhateverTheOrder_AndTheLaterFileWins()
    {
        var first = Write("first.env", "a=first\nb=first\nc=first");
        var second = Write("second.json", """{ "b": "second", "c": "second" }""");

        var options = RunArguments.Parse(["--set", "c=set", "--variables", first, "--variables", second, "--environment", "staging"]);

        Assert.Equal("first", options.VariableOverrides["a"]);
        Assert.Equal("second", options.VariableOverrides["b"]);
        Assert.Equal("set", options.VariableOverrides["c"]);
        Assert.Equal("staging", options.VariableOverrides["environment"]);
        Assert.Equal([first, second], options.VariablesFiles);
    }

    [Fact]
    public async Task VariablesFile_SetsAParameter_AndASecretOneIsRedacted()
    {
        var path = Write("secrets.env", "api_key=hunter2-from-file");
        var logger = new CapturingLogger();
        var workflow = new Workflow("test")
            .WithParameter("api_key", fromEnvironment: "LOOM_TEST_UNSET_VARIABLE_3", secret: true)
            .Step("log", context => context.Workflow.Logger.LogInformationMessage($"key is {context.Workflow.Variables["api_key"]}"));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse(["--variables", path]), logger));

        Assert.Contains(logger.Messages, m => m.Contains("key is ***"));
        Assert.DoesNotContain(logger.Messages, m => m.Contains("hunter2-from-file"));
    }

    [Fact]
    public async Task UserSecrets_SetAParameter_AndAreAlwaysRedacted()
    {
        var path = Write("secrets.json", """{ "api_key": "hunter2-user-secret" }""");
        var logger = new CapturingLogger();
        var workflow = new Workflow("test")
            .WithUserSecretsFile(path)
            .WithParameter("api_key")
            .Step("log", context => context.Workflow.Logger.LogInformationMessage($"key is {context.Workflow.Variables["api_key"]}"));

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), logger));

        Assert.Contains(logger.Messages, m => m.Contains("key is ***"));
        Assert.DoesNotContain(logger.Messages, m => m.Contains("hunter2-user-secret"));
    }

    [Fact]
    public async Task UserSecrets_LoseToSetAndVariablesFiles_ButWinOverEnvironmentAndDefault()
    {
        const string environmentName = "LOOM_TEST_USER_SECRETS_ENVIRONMENT";
        var secrets = Write("secrets.json", """{ "a": "secret", "b": "secret", "c": "secret", "d": "secret" }""");
        var file = Write("vars.env", "b=file");
        Environment.SetEnvironmentVariable(environmentName, "environment");
        try
        {
            IReadOnlyDictionary<string, string>? seen = null;
            var workflow = new Workflow("test")
                .WithUserSecretsFile(secrets)
                .WithParameter("a", defaultValue: "default")
                .WithParameter("b")
                .WithParameter("c")
                .WithParameter("d", fromEnvironment: environmentName)
                .Step("use", context => seen = new Dictionary<string, string>(context.Workflow.Variables));

            Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse(["--variables", file, "--set", "c=set"]), new CapturingLogger()));

            Assert.Equal("secret", seen!["a"]);
            Assert.Equal("file", seen["b"]);
            Assert.Equal("set", seen["c"]);
            Assert.Equal("secret", seen["d"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(environmentName, null);
        }
    }

    [Fact]
    public async Task UserSecrets_MissingFile_IsFine()
    {
        var workflow = new Workflow("test")
            .WithUserSecretsFile(Path.Combine(_root, "none", "secrets.json"))
            .WithParameter("configuration", defaultValue: "Release")
            .Step("build", _ => { });

        Assert.Equal(0, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger()));
    }

    [Fact]
    public async Task UserSecrets_Malformed_FailsBeforeAnythingRuns()
    {
        var path = Write("secrets.json", "{ not json");
        var ran = false;
        var workflow = new Workflow("test").WithUserSecretsFile(path).Step("build", _ => ran = true);

        var output = await ConsoleCapture.CaptureAsync(async () =>
            Assert.Equal(1, await workflow.RunAsync(RunArguments.Parse([]), new CapturingLogger())));

        Assert.False(ran);
        Assert.Contains("user secrets", output);
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("has space")]
    public void UserSecrets_RejectsAnIdThatIsntAName(string id)
    {
        Assert.Contains("user secrets id", Assert.Throws<LoomException>(() => new Workflow("test").WithUserSecrets(id)).Message);
    }

    [Fact]
    public void UserSecrets_PathIsWhereDotnetUserSecretsKeepsThem()
    {
        var path = Workflow.UserSecretsPath("my-id");

        Assert.EndsWith(Path.Combine("my-id", "secrets.json"), path);
        Assert.Contains(OperatingSystem.IsWindows() ? Path.Combine("Microsoft", "UserSecrets") : Path.Combine(".microsoft", "usersecrets"), path);
    }
}
