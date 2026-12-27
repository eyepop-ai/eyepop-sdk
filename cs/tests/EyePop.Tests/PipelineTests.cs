using Xunit;

namespace EyePop.Tests;

public partial class StreamingTests
{
    [Fact]
    public async Task Disposing_a_pipeline_cancels_its_run_in_flight()
    {
        var keptPipeline = Client().Connect("eyepop.person:latest");
        await using var run = keptPipeline.RunStreamingAsync(Camera, TestCancellation).GetAsyncEnumerator(TestCancellation);
        var first = NextAsync<Result>(run);
        var server = await pipeline.NextSocketAsync();
        await ReceiveSetSourceAsync(server);
        await SendForSourceAsync(server, "start");
        await SendForSourceAsync(server, "prediction", ""","prediction":{}""");
        await first;
        var next = run.MoveNextAsync().AsTask();

        await keptPipeline.DisposeAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(RealTimeLimit, TestCancellation));
        await AssertStoppedAndQuitAsync(server);
    }

    [Fact]
    public async Task A_disposed_pipeline_refuses_to_run()
    {
        var keptPipeline = Client().Connect("eyepop.person:latest");
        await using var run = keptPipeline.RunStreamingAsync(Camera, TestCancellation).GetAsyncEnumerator(TestCancellation);

        await keptPipeline.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => keptPipeline.RunAsync([1], cancellationToken: TestCancellation));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => run.MoveNextAsync().AsTask());
        Assert.Throws<ObjectDisposedException>(() => keptPipeline.RunStreamingAsync(Camera, TestCancellation));
    }
}
