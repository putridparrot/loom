namespace Loom.Tasks.DotNet.Tests;

/// <summary>
/// Tests that set the CI system's process-wide environment variables, such as
/// <c>GITHUB_STEP_SUMMARY</c> and <c>AGENT_TEMPDIRECTORY</c>, run one at a time.
/// </summary>
[CollectionDefinition(Name)]
public sealed class CiEnvironmentCollection
{
    public const string Name = "CI environment";
}
