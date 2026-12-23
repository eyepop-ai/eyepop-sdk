using System.Text.Json.Nodes;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Examples.Tests;

public class ExampleTests
{
    private static readonly Options Plain = Options.Parse([], ["objects"]);

    private static (Example Example, StringWriter Output) NewExample(Options options)
    {
        var output = new StringWriter();
        return (new Example(new Source(new Url("https://example.com/a.jpg")), options, default, output), output);
    }

    private static PredictionMessage Prediction() =>
        new("s1", Protocol.Prediction.FromJson(JsonNode.Parse("""{"objects":[{"classLabel":"person"}]}""")));

    [Fact]
    public void A_prediction_prints_its_summary_and_is_counted()
    {
        var (example, output) = NewExample(Plain);

        example.Report(Prediction());

        Assert.Equal("prediction objects=1 [person]" + Environment.NewLine, output.ToString());
        Assert.Equal(1, example.Predictions);
    }

    // A live stream that keeps failing sends nothing else before the timeout.
    [Fact]
    public void A_retry_prints_why_the_source_is_sent_again()
    {
        var (example, output) = NewExample(Plain);

        example.Report(new RetryingMessage(RetryingMessageReason.Error, 2, 1000, Message: "401 Unauthorized"));

        Assert.Equal("retrying (attempt 2): the stream failed: 401 Unauthorized" + Environment.NewLine, output.ToString());
    }

    [Theory]
    [InlineData(EndMessageReason.Error, "boom", "boom")]
    [InlineData(EndMessageReason.Error, null, "the run ended with an error")]
    [InlineData(EndMessageReason.Preempted, null, "run was preempted")]
    public void A_run_that_ends_badly_fails_the_scenario(EndMessageReason reason, string? message, string expected)
    {
        var (example, _) = NewExample(Plain);

        var failure = Assert.Throws<ExampleFailure>(() => example.Report(new EndMessage("s1", reason, message)));

        Assert.Equal(expected, failure.Message);
    }

    [Fact]
    public void The_bundled_sample_is_found_from_any_working_directory()
    {
        var before = Environment.CurrentDirectory;
        Environment.CurrentDirectory = Path.GetTempPath();
        try
        {
            var upload = Assert.IsType<Upload>(Example.SourceFor(Plain).Media);

            Assert.Equal("image/jpeg", upload.ContentType);
        }
        finally
        {
            Environment.CurrentDirectory = before;
        }
    }
}
