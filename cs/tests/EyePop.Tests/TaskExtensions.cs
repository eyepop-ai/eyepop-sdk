namespace EyePop.Tests;

internal static class TaskExtensions
{
    public static void Ignore(this Task task) => _ = task;
}
