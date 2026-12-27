namespace EyePop;

internal sealed class Room
{
    private readonly Lock gate = new();
    private readonly Queue<TaskCompletionSource> waitingForRoom = new();
    private int photosOnSocket;
    private long photosLeft;

    public async Task<T> SendWhenRoomAsync<T>(Func<Task<T>> send, CancellationToken cancellationToken)
    {
        while (true)
        {
            long photosLeftBeforeSending;
            lock (gate)
            {
                photosOnSocket++;
                photosLeftBeforeSending = photosLeft;
            }
            Task? roomFreed = null;
            try
            {
                return await send().ConfigureAwait(false);
            }
            catch (EyePopException failure) when (failure.Code == ErrorCode.QueueFull)
            {
                roomFreed = RoomFreedSince(photosLeftBeforeSending);
                if (roomFreed is null)
                    throw;
            }
            finally
            {
                if (roomFreed is null)
                    LeaveAndWakeTheNext();
            }
            await roomFreed.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private Task? RoomFreedSince(long photosLeftBeforeSending)
    {
        lock (gate)
        {
            var anotherLeftAlready = photosLeft != photosLeftBeforeSending;
            if (!anotherLeftAlready && photosOnSocket == 1)
                return null;
            photosOnSocket--;
            if (anotherLeftAlready)
                return Task.CompletedTask;
            var roomFreed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            waitingForRoom.Enqueue(roomFreed);
            return roomFreed.Task;
        }
    }

    private void LeaveAndWakeTheNext()
    {
        lock (gate)
        {
            photosOnSocket--;
            photosLeft++;
            if (waitingForRoom.TryDequeue(out var nextWaiting))
                nextWaiting.TrySetResult();
        }
    }
}
