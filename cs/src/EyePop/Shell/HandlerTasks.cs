namespace EyePop.Shell;

/// <summary>Turns a handler that returns a <see cref="Task"/> into the one form the SDK awaits.</summary>
internal static class HandlerTasks
{
    // A null Task, as from `_ => default`, means there is nothing to wait for.
    public static Func<T, ValueTask> Awaiting<T>(Func<T, Task> handler) => notice => new ValueTask(handler(notice) ?? Task.CompletedTask);
}
