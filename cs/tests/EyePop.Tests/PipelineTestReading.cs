using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

/// <summary>Shorthand for the sources and message reads that Pipeline tests set up again and again.</summary>
internal static class PipelineTestReading
{
    public static Source Chunked(Func<Stream> open) => new(new Media.Upload("video/mp4", UploadContent.FromStream(open)));

    public static async Task<JobMessage> NextAsync(this IAsyncEnumerator<JobMessage> messages)
    {
        Assert.True(await messages.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        return messages.Current;
    }
}
