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
        var config = Config.FromEnvironment(new Dictionary<string, string> { ["EYEPOP_ENV"] = "local" });
        return (new Example(config, new Source(new Media.Url("https://example.com/a.jpg")), options, default, output), output);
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

    [Fact]
    public void Json_prints_the_prediction_as_one_line_of_json()
    {
        var (example, output) = NewExample(Plain with { Json = true });

        example.Report(Prediction());

        Assert.Equal("""{"objects":[{"classLabel":"person"}]}""" + Environment.NewLine, output.ToString());
    }

    [Fact]
    public void A_reconnecting_message_prints_its_attempt_and_why()
    {
        var (example, output) = NewExample(Plain);

        example.Report(new Reconnecting(new EyePopException(ErrorKind.ConnectionFailed, "x"), 2, TimeSpan.FromSeconds(1)));

        Assert.Equal("reconnecting (attempt 2): cannot reach EyePop; check your network connection" + Environment.NewLine, output.ToString());
    }

    [Fact]
    public void A_reconnected_message_prints_a_progress_line()
    {
        var (example, output) = NewExample(Plain);

        example.Report(new Reconnected());

        Assert.Equal("reconnected" + Environment.NewLine, output.ToString());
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

    [Theory]
    [InlineData(EndMessageReason.Eos)]
    [InlineData(EndMessageReason.Stopped)]
    public void A_run_that_ends_normally_does_not_fail(EndMessageReason reason)
    {
        var (example, _) = NewExample(Plain);

        Assert.Null(Record.Exception(() => example.Report(new EndMessage("s1", reason))));
    }

    [Theory]
    [InlineData("a.jpg", "image/jpeg")]
    [InlineData("a.JPEG", "image/jpeg")]
    [InlineData("a.png", "image/png")]
    [InlineData("a.webp", "image/webp")]
    [InlineData("a.mp4", "video/mp4")]
    [InlineData("a.bin", "application/octet-stream")]
    public void A_file_is_uploaded_with_a_content_type_from_its_extension(string name, string contentType)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + name);
        File.WriteAllBytes(path, [1, 2, 3]);
        try
        {
            var upload = Assert.IsType<Media.Upload>(Example.SourceFor(Plain with { File = path }).Media);

            Assert.Equal(contentType, upload.ContentType);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_missing_file_fails_before_any_network()
    {
        var failure = Assert.Throws<ExampleFailure>(() => Example.SourceFor(Plain with { File = "/no/such/a.jpg" }));

        Assert.Equal("file not found: /no/such/a.jpg", failure.Message);
    }

    [Fact]
    public void A_url_is_sent_as_a_url() =>
        Assert.Equal(
            new Media.Url("https://example.com/a.jpg"),
            Example.SourceFor(Plain with { Url = "https://example.com/a.jpg" }).Media);

    [Fact]
    public void The_bundled_sample_is_found_from_any_working_directory()
    {
        var before = Environment.CurrentDirectory;
        Environment.CurrentDirectory = Path.GetTempPath();
        try
        {
            var upload = Assert.IsType<Media.Upload>(Example.SourceFor(Plain).Media);

            Assert.Equal("image/jpeg", upload.ContentType);
        }
        finally
        {
            Environment.CurrentDirectory = before;
        }
    }
}
