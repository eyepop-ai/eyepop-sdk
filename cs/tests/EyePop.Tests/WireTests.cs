using System.Text.Json;
using Xunit;

namespace EyePop.Tests;

public class WireTests
{
    private static Message Decode(string json) => JsonSerializer.Deserialize<Message>(json, Json.Options)!;

    [Fact]
    public void A_prediction_decodes_when_type_is_not_first()
    {
        var message = Decode("""
            {"prediction":{"timestamp":9000000000,"source_width":1920,"track_events":[{"track_id":7,"is_ended":true}],
              "objects":[{"classLabel":"person","trackId":7,"keyPoints":[{"points":[{"x":1.5,"classLabel":"nose"}]}]}]},
             "id":"source","type":"prediction"}
            """);

        var prediction = message.Prediction!.Prediction;
        var person = Assert.Single(prediction.Objects!);
        var nose = Assert.Single(Assert.Single(person.KeyPoints!).Points!);
        Assert.Equal(9_000_000_000, prediction.Timestamp);
        Assert.Equal(1920, prediction.SourceWidth);
        Assert.True(Assert.Single(prediction.TrackEvents!).IsEnded);
        Assert.Equal(("person", 7L), (person.ClassLabel, person.TrackId));
        Assert.Equal(("nose", 1.5), (nose.ClassLabel, nose.X));
    }

    [Fact]
    public void A_message_of_an_unknown_type_is_skipped()
    {
        using var hologram = JsonDocument.Parse("""{"type":"hologram","id":"source","depth":3}""");

        Assert.Null(PipelineSocket.MessageIn(hologram.RootElement));
    }

    [Fact]
    public void A_known_message_that_does_not_read_throws()
    {
        using var evicted = JsonDocument.Parse("""{"type":"end","id":"source","reason":"evicted"}""");

        Assert.Throws<JsonException>(() => PipelineSocket.MessageIn(evicted.RootElement));
    }

    [Theory]
    [InlineData("""{"type":"send","id":"photo-1"}""")]
    [InlineData("""{"type":"credit","id":"photo-1"}""")]
    [InlineData("""{"type":"dropped","id":"source"}""")]
    [InlineData("""{"type":"usage","id":"source"}""")]
    [InlineData("""{"type":"error","error":"overloaded"}""")]
    public void A_message_reads_when_the_server_leaves_out_its_zero_or_empty_values(string json)
    {
        using var message = JsonDocument.Parse(json);

        Assert.NotNull(PipelineSocket.MessageIn(message.RootElement));
    }

    [Theory]
    [InlineData("eyepop.person", "eyepop.person:latest")]
    [InlineData("eyepop.person:1.2", "eyepop.person:1.2")]
    public void An_ability_name_is_a_pop_that_runs_it_at_latest_unless_versioned(string name, string ability)
    {
        Pop pop = name;

        Assert.Equal(ability, Assert.Single(pop.Components).Inference!.Ability);
    }

    [Fact]
    public void A_pop_is_written_as_the_schema_has_it_and_reads_back()
    {
        const string wire = """
            {"components":[{"type":"inference","ability":"eyepop.person:latest","id":1,"forward":{
              "operator":{"type":"crop","crop":{"maxItems":8}},
              "targets":[{"type":"tracking","tracker":"botsort","maxAgeSeconds":2.5,"forward":{
                "operator":{"type":"select_crop","select":{}},"targets":[{"type":"forward"}]}}]}}]}
            """;
        var pop = new Pop
        {
            Components =
            [
                new InferenceComponent
                {
                    Id = 1,
                    Ability = "eyepop.person:latest",
                    Forward = new PopForward
                    {
                        Operator = new PopForwardOperator { Type = OperatorType.Crop, Crop = new PopCrop { MaxItems = 8 } },
                        Targets =
                        [
                            new TrackingComponent
                            {
                                Tracker = Tracker.Botsort,
                                MaxAgeSeconds = 2.5,
                                Forward = new PopForward
                                {
                                    Operator = new PopForwardOperator { Type = OperatorType.SelectCrop, Select = new PopSelect() },
                                    Targets = [new ForwardComponent()],
                                },
                            },
                        ],
                    },
                },
            ],
        };

        var written = JsonSerializer.Serialize(pop, Json.Options);
        var readBack = JsonSerializer.Deserialize<Pop>(wire, Json.Options);

        AssertSameJson(wire, written);
        AssertSameJson(wire, JsonSerializer.Serialize(readBack, Json.Options));
    }

    [Fact]
    public void A_set_source_command_is_written_flat_with_its_options_and_group_members()
    {
        var options = new SourceOptions { Roi = new RoiRectangle(x: 1, y: 2, width: 3, height: 4) };
        var command = SetSource.For("photo-1", options) with
        {
            Group =
            [
                new GroupMember { Url = "https://example.com/a.jpg" },
                new GroupMember { Upload = new GroupMemberUploadUpload { ContentType = "image/jpeg" } },
            ],
        };

        var written = JsonSerializer.Serialize(command, Json.Options);

        AssertSameJson(
            """
            {"type":"setSource","id":"photo-1","roi":{"type":"rectangle","x":1,"y":2,"width":3,"height":4},
             "group":[{"url":"https://example.com/a.jpg"},{"upload":{"contentType":"image/jpeg"}}]}
            """,
            written);
    }

    [Fact]
    public void Recording_options_are_written_with_the_names_the_server_takes()
    {
        var options = new SourceOptions
        {
            MotionDetect = true,
            MediaCacheSeconds = 600,
            RecordingQuality = RecordingQuality.High,
            RecordMotionOnly = true,
            MotionPreRoll = 1.5,
            MotionPostRoll = 2,
        };

        var written = JsonSerializer.Serialize(SetSource.For("source", options), Json.Options);

        AssertSameJson(
            """
            {"type":"setSource","id":"source","motionDetect":true,"mediaCacheSeconds":600,"recordingQuality":"high",
             "recordMotionOnly":true,"motionPreRoll":1.5,"motionPostRoll":2}
            """,
            written);
    }

    [Fact]
    public void A_prediction_tells_the_motion_it_belongs_to()
    {
        var message = Decode("""
            {"type":"prediction","id":"source","prediction":{"motions":[{"begin_timestamp":1000,"finished_timestamp":5000}]}}
            """);

        var motion = Assert.Single(message.Prediction!.Prediction.Motions!);
        Assert.Equal((1000L, 5000L), (motion.BeginTimestamp, motion.FinishedTimestamp));
    }

    private static void AssertSameJson(string expected, string actual) =>
        Assert.True(JsonElement.DeepEquals(JsonElement.Parse(expected), JsonElement.Parse(actual)), actual);
}
