namespace Loom.Core;

/// <summary>Base type for errors Loom raises deliberately (bad project file, unknown task, etc.) as opposed to bugs.</summary>
public class LoomException : Exception
{
    public LoomException(string message) : base(message)
    {
    }

    public LoomException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>Raised by a task when a step fails; the CLI surfaces the message and exits non-zero without a stack trace.</summary>
public sealed class LoomTaskException : LoomException
{
    public LoomTaskException(string message) : base(message)
    {
    }

    public LoomTaskException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
