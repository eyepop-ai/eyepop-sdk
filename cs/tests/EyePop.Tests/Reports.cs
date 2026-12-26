namespace EyePop.Tests;

internal sealed class Reports : IProgress<Status>
{
    private readonly TaskCompletionSource firstStatus = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public List<Status> Statuses { get; } = [];

    public Task FirstStatus => firstStatus.Task;

    public void Report(Status value)
    {
        Statuses.Add(value);
        firstStatus.TrySetResult();
    }
}
