using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>Shorthand for the sources and message reads that Pipeline tests set up again and again.</summary>
internal static class PipelineTestReading
{
    public static Source Chunked(Func<Stream> open) => new(new Media.Upload("video/mp4", UploadContent.FromStream(open)));

    public static async Task<List<RunMessage>> Take(IAsyncEnumerator<RunMessage> messages, int count)
    {
        var taken = new List<RunMessage>();
        while (taken.Count < count && await messages.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)))
        {
            taken.Add(messages.Current);
        }
        return taken;
    }

    public static async Task<List<long?>> TimestampsOf(Run run, int count)
    {
        var timestamps = new List<long?>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await foreach (var p in run.WithCancellation(timeout.Token))
        {
            timestamps.Add(p.Timestamp);
            if (timestamps.Count == count) break;
        }
        return timestamps;
    }

    public static async Task<RunMessage> NextAsync(this IAsyncEnumerator<RunMessage> messages)
    {
        Assert.True(await messages.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        return messages.Current;
    }
}
