using System.Runtime.CompilerServices;

namespace Loom.Tests;

/// <summary>
/// Compiled into every test project (see Directory.Build.props). When the tests run in CI, the
/// workflows they run would detect it and emit logging commands, so a test's deliberate failure
/// would show up as a real annotation on the build. Tests that check detection set these again.
/// </summary>
internal static class CiEnvironmentReset
{
    [ModuleInitializer]
    internal static void Reset()
    {
        Environment.SetEnvironmentVariable("TF_BUILD", null);
        Environment.SetEnvironmentVariable("GITHUB_ACTIONS", null);
    }
}
