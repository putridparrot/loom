namespace Loom.Core;

/// <summary>Where <see cref="TargetBuilder.RequireConfirmation"/> asks: the console, or a test's stand-in.</summary>
internal interface IConfirmationPrompt
{
    /// <summary>False when nobody can answer, e.g. input is redirected, so asking would hang or read a pipe.</summary>
    bool CanAsk { get; }

    /// <summary>Shows <paramref name="question"/> and returns the answer, or null at the end of input.</summary>
    string? Ask(string question);
}

/// <summary>Asks on the console: the question on standard error, so standard output stays the run's.</summary>
internal sealed class ConsoleConfirmationPrompt : IConfirmationPrompt
{
    public static ConsoleConfirmationPrompt Instance { get; } = new();

    public bool CanAsk => !Console.IsInputRedirected && Environment.UserInteractive;

    public string? Ask(string question)
    {
        Console.Error.Write(question);
        return Console.ReadLine();
    }
}
