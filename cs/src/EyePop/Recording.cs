using System.Globalization;
using System.Text.Json.Serialization;

namespace EyePop;

/// <summary>A recording, from <see cref="EyePopClient.Recording"/>. Every time is in nanoseconds, as the <see cref="Prediction.Timestamp"/> of a prediction.</summary>
public class Recording
{
    private readonly RecordingApi api;
    private readonly string escapedMediaId;

    /// <summary>For a mock in tests, such as one from Moq or NSubstitute. A recording made this way cannot be read.</summary>
    protected Recording()
    {
        api = null!;
        escapedMediaId = null!;
    }

    internal Recording(RecordingApi api, string mediaId)
    {
        this.api = api;
        escapedMediaId = Uri.EscapeDataString(mediaId);
    }

    /// <summary>The first and the last moment EyePop holds now.</summary>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <exception cref="EyePopException">EyePop or the network failed.</exception>
    public virtual Task<RecordingRange> RangeAsync(CancellationToken cancellationToken = default) =>
        api.GetAsync($"{escapedMediaId}/range", ReadRangeAsync, cancellationToken);

    /// <summary>The frame at a moment, as a JPEG. A moment that is not recorded yet is tried again for up to 30 seconds.</summary>
    /// <param name="timestamp">The moment, such as the <see cref="Prediction.Timestamp"/> of a prediction.</param>
    /// <param name="options">Cuts and shrinks the frame.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <exception cref="EyePopException">EyePop or the network failed.</exception>
    public virtual Task<RecordingFrame> FrameAsync(
        long timestamp, FrameOptions? options = null, CancellationToken cancellationToken = default)
    {
        var query = FrameQuery(timestamp, options ?? new FrameOptions());
        return api.GetAsync($"{escapedMediaId}/frame?{query}", ReadFrameAsync, cancellationToken);
    }

    /// <summary>An MP4 that streams, with its real bounds. An end that is not recorded yet is tried again for up to 30 seconds.</summary>
    /// <param name="start">The first moment.</param>
    /// <param name="end">The last moment.</param>
    /// <param name="cancellationToken">Stops the read until the clip starts. Reading its <see cref="RecordingClip.Video"/> takes its own.</param>
    /// <exception cref="EyePopException">EyePop or the network failed.</exception>
    public virtual Task<RecordingClip> ClipAsync(long start, long end, CancellationToken cancellationToken = default)
    {
        var query = string.Create(CultureInfo.InvariantCulture, $"start={start}&end={end}");
        return api.GetAsync($"{escapedMediaId}/clip?{query}", OpenClipAsync, cancellationToken);
    }

    /// <summary>How the upload to the dataset is doing, for a source with <see cref="SourceOptions.Dataset"/>.</summary>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <exception cref="EyePopException">EyePop or the network failed.</exception>
    public virtual Task<DatasetStatus> DatasetStatusAsync(CancellationToken cancellationToken = default) =>
        api.GetAsync($"{escapedMediaId}/dataset", ReadDatasetStatusAsync, cancellationToken);

    private static string FrameQuery(long timestamp, FrameOptions options)
    {
        var query = string.Create(CultureInfo.InvariantCulture, $"timestamp={timestamp}");
        if (options.Box is { } box)
            query += $"&bbox={WholePixelsAround(box)}";
        if (options.MaxWidth is { } maxWidth)
            query += string.Create(CultureInfo.InvariantCulture, $"&maxWidth={maxWidth}");
        if (options.MaxHeight is { } maxHeight)
            query += string.Create(CultureInfo.InvariantCulture, $"&maxHeight={maxHeight}");
        return query;
    }

    private static string WholePixelsAround(FrameBox box)
    {
        var left = Math.Floor(box.X);
        var top = Math.Floor(box.Y);
        var width = Math.Ceiling(box.X + box.Width) - left;
        var height = Math.Ceiling(box.Y + box.Height) - top;
        return string.Create(CultureInfo.InvariantCulture, $"{left},{top},{width},{height}");
    }

    private static async Task<RecordingRange> ReadRangeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var answer = await Answer.ReadToEndAsync(response, cancellationToken).ConfigureAwait(false);
        var range = answer.Read<RangeAnswer>();
        return new RecordingRange(range.StartNs, range.EndNs);
    }

    private static async Task<RecordingFrame> ReadFrameAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var computeUnits = ComputeUnitsOf(response);
        var answer = await Answer.ReadToEndAsync(response, cancellationToken).ConfigureAwait(false);
        return new RecordingFrame { Image = answer.Body, ComputeUnits = computeUnits };
    }

    private static async Task<DatasetStatus> ReadDatasetStatusAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var answer = await Answer.ReadToEndAsync(response, cancellationToken).ConfigureAwait(false);
        return answer.Read<DatasetStatus>();
    }

    private static async Task<RecordingClip> OpenClipAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (NumberIn(response, "X-Start-Ns") is not { } start || NumberIn(response, "X-End-Ns") is not { } end)
        {
            response.Dispose();
            throw new EyePopException(ErrorCode.UnexpectedAnswer);
        }

        var video = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return new RecordingClip { Video = video, Start = start, End = end, ComputeUnits = ComputeUnitsOf(response) };
    }

    private static double ComputeUnitsOf(HttpResponseMessage response)
    {
        var milliComputeUnits = NumberIn(response, "X-Milli-Compute-Units") ?? 0;
        return milliComputeUnits / 1000.0;
    }

    private static long? NumberIn(HttpResponseMessage response, string header) =>
        response.Headers.TryGetValues(header, out var values)
            && long.TryParse(values.First(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;

    private sealed record RangeAnswer
    {
        [JsonPropertyName("start_ns")] public required long StartNs { get; init; }
        [JsonPropertyName("end_ns")] public required long EndNs { get; init; }
    }
}
