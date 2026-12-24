using System.Runtime.CompilerServices;

namespace Loom.Tests;

/// <summary>
/// Compiled into every test project (see Directory.Build.props). When the tests run in CI, the
/// workflows they run would detect it and emit logging commands, so a test's deliberate failure
/// would show up as a real annotation on the build. Tests that check detection set these again.
/// The files a CI system gives a job go too: a test that runs a workflow with --ci github or
/// --ci azure would otherwise write its outputs, and its run's summary table, deliberate failures
/// included, to the real job's. Tests of those set their own.
/// The branch and commit variables go too: git-info would read the CI run's branch for a test repository, and --affected its pull request's.
/// </summary>
internal static class CiEnvironmentReset
{
    [ModuleInitializer]
    internal static void Reset()
    {
        foreach (var name in (string[])[
            "TF_BUILD", "GITHUB_ACTIONS",
            "GITHUB_STEP_SUMMARY", "GITHUB_OUTPUT", "AGENT_TEMPDIRECTORY",
            "GITHUB_REF", "GITHUB_BASE_REF", "SYSTEM_PULLREQUEST_TARGETBRANCH", "GITHUB_HEAD_REF", "GITHUB_SHA", "BUILD_SOURCEBRANCH", "BUILD_SOURCEVERSION"])
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }
}
