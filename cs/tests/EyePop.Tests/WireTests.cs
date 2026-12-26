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
}
