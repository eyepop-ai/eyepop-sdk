using System.Text.Json;
using Xunit;

namespace EyePop.Tests;

public class WireTests
{
    private static Message Decode(string json) => JsonSerializer.Deserialize<Message>(json, Json.Options)!;

    [Theory]
    [InlineData(typeof(ResultMessage), """{"type":"result","id":"pop","contentType":"text/vnd.graphviz"}""")]
    [InlineData(typeof(Send), """{"type":"send","id":"photo-1","credit":1048576,"member":1}""")]
    [InlineData(typeof(Credit), """{"type":"credit","id":"photo-1","bytes":65536}""")]
    [InlineData(typeof(Credit), """{"type":"credit","id":"photo-1"}""")]
    [InlineData(typeof(StartMessage), """{"type":"start","id":"source"}""")]
    [InlineData(typeof(PredictionMessage), """{"type":"prediction","id":"source","prediction":{"source_width":1920}}""")]
    [InlineData(typeof(DroppedMessage), """{"type":"dropped","id":"source","count":3}""")]
    [InlineData(typeof(UsageMessage), """{"type":"usage","id":"source","milliComputeUnits":1200}""")]
    [InlineData(typeof(UsageMessage), """{"type":"usage","id":"source"}""")]
    [InlineData(typeof(StatusMessage), """{"type":"status","id":"source","state":"warming","message":"the model is loading"}""")]
    [InlineData(typeof(WarningMessage), """{"type":"warning","id":"source","message":"dropped 3 events","info":{"code":"x"}}""")]
    [InlineData(typeof(EndMessage), """{"type":"end","id":"source","reason":"eos","milliComputeUnits":2500}""")]
    [InlineData(typeof(Done), """{"type":"done"}""")]
    [InlineData(typeof(Pong), """{"type":"pong","id":"ping"}""")]
    [InlineData(typeof(ErrorMessage), """{"type":"error","error":"credit_exceeded","message":"too many bytes"}""")]
    public void Each_server_message_decodes_to_its_record(Type expected, string json) =>
        Assert.IsType(expected, Decode(json));

    [Fact]
    public void A_prediction_decodes_when_type_is_not_first()
    {
        var message = Decode("""
            {"prediction":{"timestamp":9000000000,"source_width":1920,"track_events":[{"track_id":7,"is_ended":true}],
              "objects":[{"classLabel":"person","trackId":7,"keyPoints":[{"points":[{"x":1.5,"classLabel":"nose"}]}]}]},
             "id":"source","type":"prediction"}
            """);

        var prediction = Assert.IsType<PredictionMessage>(message).Prediction;
        var person = Assert.Single(prediction.Objects);
        var nose = Assert.Single(Assert.Single(person.KeyPoints!).Points!);
        Assert.Equal(9_000_000_000, prediction.Timestamp);
        Assert.Equal(1920, prediction.SourceWidth);
        Assert.True(Assert.Single(prediction.TrackEvents!).IsEnded);
        Assert.Equal(("person", 7L), (person.ClassLabel, person.TrackId));
        Assert.Equal(("nose", 1.5), (nose.ClassLabel, nose.X));
    }

    [Fact]
    public void A_prediction_keeps_members_it_does_not_know()
    {
        var message = Decode("""{"type":"prediction","id":"source","prediction":{"embeddings":[0.25],"objects":[{"features":{"age":31}}]}}""");

        var prediction = Assert.IsType<PredictionMessage>(message).Prediction;
        Assert.Equal(0.25, prediction.AdditionalProperties!["embeddings"]![0]!.GetValue<double>());
        Assert.Equal(31, Assert.Single(prediction.Objects).AdditionalProperties!["features"]!["age"]!.GetValue<int>());
    }

    [Fact]
    public void A_message_of_an_unknown_type_decodes_to_a_bare_message() =>
        Assert.IsType<Message>(Decode("""{"type":"hologram","id":"source","depth":3}"""));

    [Fact]
    public void An_unknown_end_reason_is_kept()
    {
        var message = Decode("""{"type":"end","id":"source","reason":"evicted"}""");

        Assert.Equal("evicted", Assert.IsType<EndMessage>(message).Reason);
    }

    [Theory]
    [InlineData("eyepop.person", "eyepop.person:latest")]
    [InlineData("eyepop.person:1.2", "eyepop.person:1.2")]
    public void An_ability_name_is_a_pop_that_runs_it_at_latest_unless_versioned(string name, string ability)
    {
        Pop pop = name;

        Assert.Equal(ability, Assert.IsType<InferenceComponent>(Assert.Single(pop.Components)).Ability);
    }

    [Fact]
    public void A_pop_is_written_as_the_schema_has_it_and_reads_back()
    {
        const string wire = """
            {"components":[{"type":"inference","ability":"eyepop.person:latest","id":1,"forward":{
              "operator":{"type":"crop","crop":{"maxItems":8}},
              "targets":[{"type":"tracking","tracker":"botsort","maxAgeSeconds":2.5,"forward":{
                "operator":{"type":"select_crop","select":{"mode":"most_relevant"}},"targets":[{"type":"forward"}]}}]}}]}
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
                        Operator = new PopForwardOperator { Type = PopForwardOperatorType.Crop, Crop = new PopCrop { MaxItems = 8 } },
                        Targets =
                        [
                            new TrackingComponent
                            {
                                Tracker = Tracker.BotSort,
                                MaxAgeSeconds = 2.5,
                                Forward = new PopForward
                                {
                                    Operator = new PopForwardOperator { Type = PopForwardOperatorType.SelectCrop, Select = new PopSelect() },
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
        ICommand command = new SetSource
        {
            Id = "photo-1",
            Roi = new RoiRectangle { X = 1, Y = 2, Width = 3, Height = 4 },
            Group =
            [
                new GroupMemberUrl { Url = "https://example.com/a.jpg" },
                new GroupMemberUpload { Upload = new GroupMemberUploadUpload { ContentType = "image/jpeg" } },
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
    public void Every_enum_member_is_written_as_its_schema_string()
    {
        static string Write<T>() where T : struct, Enum => JsonSerializer.Serialize(Enum.GetValues<T>(), Json.Options);

        Assert.Equal(
            """["image_classification","object_detection","key_points","ocr","mesh","feature_vector","semantic_segmentation","segmentation","raw"]""",
            Write<InferenceType>());
        Assert.Equal("""["deepsort","botsort"]""", Write<Tracker>());
        Assert.Equal("""["small_or_crowded","large_and_sparse"]""", Write<TrackerMode>());
        Assert.Equal("""["random_walk","constant_velocity","constant_acceleration"]""", Write<MotionModel>());
        Assert.Equal(
            """["all_pixels","polygon","convex_hull","hough_circles","circle","triangle","rectangle"]""",
            Write<ContourType>());
        Assert.Equal(
            """["full","crop","crop_with_full_fallback","select_crop","select_full"]""",
            Write<PopForwardOperatorType>());
        Assert.Equal("""["queue","preempt"]""", Write<SourceMode>());
        Assert.Equal("""["buffer","stream"]""", Write<VideoMode>());
        Assert.Equal("""["prediction.made","prediction.tracked","prediction.selected"]""", Write<SourceEvent>());
        Assert.Equal(
            """["prediction.made","prediction.tracked","prediction.selected","stream.status_changed"]""",
            Write<OutputEvent>());
        Assert.Equal("""["full","envelopeOnly","contentOnly"]""", Write<OutputFormat>());
    }

    private static void AssertSameJson(string expected, string actual) =>
        Assert.True(JsonElement.DeepEquals(JsonElement.Parse(expected), JsonElement.Parse(actual)), actual);
}
