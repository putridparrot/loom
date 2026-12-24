using System.Reflection;

namespace Loom.Core;

/// <summary>The version of Loom that is running.</summary>
internal static class LoomVersion
{
    /// <summary>Set by <c>loom doctor</c> to its own version, for a C# workflow to compare with the one it references.</summary>
    public const string CliVariable = "LOOM_CLI_VERSION";

    /// <summary>With the commit it was built from, e.g. <c>0.2.0+&lt;commit&gt;</c>.</summary>
    public static string Full { get; } =
        typeof(LoomVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    /// <summary>Without the commit, as in a <c>#:package</c> line.</summary>
    public static string Package => Full.Split('+')[0];

    /// <summary>The numbers of a version, without a label such as <c>-beta.1</c>; null for one that isn't exact, such as <c>0.*</c>.</summary>
    public static Version? Parse(string text) => Version.TryParse(text.Split('-', '+')[0], out var version) ? version : null;
}
