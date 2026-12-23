using EyePop.Protocol;

namespace EyePop.Examples;

public sealed class Example(Source source, Options options, CancellationToken ct, TextWriter? output = null)
{
    private readonly TextWriter _out = output ?? Console.Out;

    public Source Source => source;
    public CancellationToken Ct => ct;

    /// <summary>How many predictions arrived: a timeout with none points at the network.</summary>
    public int Predictions { get; private set; }

    /// <summary>Prints one run message. A run that ends in error or is preempted fails the scenario.</summary>
    public void Report(RunMessage message)
    {
        switch (message)
        {
            case PredictionMessage p:
                Predictions++;
                _out.WriteLine(options.Json ? p.Prediction.ToJson().ToJsonString() : Summary.Line(p.Prediction));
                break;
            case ReconnectingMessage r:
                _out.WriteLine($"reconnecting (attempt {r.Attempt}): {Failure.Describe(r.Cause)}");
                break;
            case RetryingMessage r:
                _out.WriteLine($"retrying (attempt {r.Attempt}): {Failure.Describe(r)}");
                break;
            case ReconnectedMessage:
                _out.WriteLine("reconnected");
                break;
            case EndMessage { Reason: EndMessageReason.Error } end:
                throw new ExampleFailure(end.Message ?? "the run ended with an error");
            case EndMessage { Reason: EndMessageReason.Preempted }:
                throw new ExampleFailure("run was preempted");
        }
    }

    /// <summary>The media to process: --url, else --file, else the bundled sample.</summary>
    public static Source SourceFor(Options options)
    {
        if (options.Url is { } url) return new Source(new Url(url));

        var path = options.File ?? Path.Combine(AppContext.BaseDirectory, "media", "sample.jpg");
        if (!File.Exists(path)) throw new ExampleFailure($"file not found: {path}");

        var contentType = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".mp4" => "video/mp4",
            ".jpg" or ".jpeg" => "image/jpeg",
            _ => "application/octet-stream",
        };
        return new Source(new Upload(contentType, File.ReadAllBytes(path)));
    }
}
