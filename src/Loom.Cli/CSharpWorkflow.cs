using System.ComponentModel;
using System.Diagnostics;
using Loom.Core;

namespace Loom.Cli;

/// <summary>
/// Runs a C# workflow (<c>*.loom.cs</c>) with <c>dotnet run</c>, so <c>loom run</c> starts both kinds
/// of workflow. The workflow reads its own options, with the Loom version it references.
/// </summary>
internal static class CSharpWorkflow
{
    public static bool IsCSharp(string file) => file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for what <c>loom &lt;file&gt;</c> runs without the word <c>run</c>.</summary>
    public static bool IsWorkflowFile(string argument) =>
        !argument.StartsWith('-') && (IsCSharp(argument) || argument.EndsWith(".json", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The arguments for <c>dotnet</c>. <c>--file</c> because a bare file name is passed to the project in
    /// the current directory, if there is one; <c>--</c> because dotnet would otherwise keep options it
    /// has too, <c>--environment</c> among them, without a word.
    /// </summary>
    public static IReadOnlyList<string> Arguments(string file, IReadOnlyList<string> options) =>
        // A "--" out of habit from dotnet run is fine.
        ["run", "--file", file, "--", .. options.Count > 0 && options[0] == "--" ? options.Skip(1) : options];

    /// <summary>
    /// Runs the workflow in the current directory, as <c>dotnet run</c> does, and returns its exit code. It
    /// shares this process's console, so colours, questions and redirection work as they would without <c>loom</c>.
    /// </summary>
    public static async Task<int> RunAsync(string file, IReadOnlyList<string> options) => (await StartAsync(file, options, capture: false)).ExitCode;

    /// <summary>Runs it and returns what it wrote to standard output.</summary>
    public static Task<(int ExitCode, string Output)> CaptureAsync(string file, IReadOnlyList<string> options) => StartAsync(file, options, capture: true);

    private static async Task<(int ExitCode, string Output)> StartAsync(string file, IReadOnlyList<string> options, bool capture)
    {
        if (!File.Exists(file))
        {
            throw new LoomException($"Workflow file not found: '{file}'.");
        }

        var startInfo = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = capture };
        foreach (var argument in Arguments(file, options))
        {
            startInfo.ArgumentList.Add(argument);
        }

        // Ctrl+C reaches the workflow too. It decides when to stop, after its finally steps, so wait for it.
        ConsoleCancelEventHandler leaveItToTheWorkflow = (_, e) => e.Cancel = true;
        Console.CancelKeyPress += leaveItToTheWorkflow;
        try
        {
            using var process = Process.Start(startInfo)!;
            var output = capture ? await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false) : "";
            await process.WaitForExitAsync().ConfigureAwait(false);
            return (process.ExitCode, output);
        }
        catch (Win32Exception ex)
        {
            throw new LoomException($"Could not start 'dotnet' to run '{file}': {ex.Message}. A C# workflow needs the .NET 10 SDK or later.");
        }
        finally
        {
            Console.CancelKeyPress -= leaveItToTheWorkflow;
        }
    }
}
