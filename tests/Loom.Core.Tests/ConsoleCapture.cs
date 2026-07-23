using System.Text;

namespace Loom.Core.Tests;

/// <summary>Redirects Console.Out/Console.Error for the duration of an action and returns what was written. Relies on the assembly running its test collections sequentially (see AssemblyInfo.cs) since Console is global state.</summary>
internal static class ConsoleCapture
{
    public static async Task<string> CaptureAsync(Func<Task> action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var writer = new StringWriter(new StringBuilder());

        Console.SetOut(writer);
        Console.SetError(writer);
        try
        {
            await action();
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }

        return writer.ToString();
    }
}
