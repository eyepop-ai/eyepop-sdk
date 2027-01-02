using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace EyePop.Tests;

public class ListTests
{
    private static readonly TimeSpan RealTimeLimit = TimeSpan.FromSeconds(10);

    private readonly FakeEyePop eyePop = new();
    private readonly FakePipeline pipeline = new();

    private static CancellationToken TestCancellation => TestContext.Current.CancellationToken;

    private static Photo Dog => Photo.FromUrl("https://example.com/dog.jpg");

    private static Photo Cat => Photo.FromUrl("https://example.com/cat.jpg");

    private static Photo Bird => Photo.FromUrl("https://example.com/bird.jpg");

    private EyePopClient Client(Func<string, Stream>? openFile = null)
    {
        var dependencies = eyePop.Dependencies() with
        {
            OpenWebSocket = pipeline.OpenAsync,
            OpenFile = openFile ?? (path => throw new FileNotFoundException(path)),
        };
        return new EyePopClient(null, dependencies);
    }

    private async Task<FakeServerSocket> NextSocketWithPopAsync()
    {
        var server = await pipeline.NextSocketAsync();
        Assert.Equal("setPop", await server.ReceiveCommandAsync());
        await server.SendAsync("""{"type":"result","id":"pop"}""");
        return server;
    }

    private static async Task<(JsonNode SetSource, byte[] Media)> ReceiveSetSourceAsync(FakeServerSocket server)
    {
        var frame = await server.ReceiveAsync();
        if (frame.Type == WebSocketMessageType.Text)
            return (JsonNode.Parse(frame.Bytes)!, []);

        Assert.Equal(2, frame.Bytes[0]);
        var headerLength = (int)BinaryPrimitives.ReadUInt32BigEndian(frame.Bytes.AsSpan(1));
        var setSource = JsonNode.Parse(frame.Bytes.AsSpan(5, headerLength))!;
        return (setSource, frame.Bytes[(5 + headerLength)..]);
    }

    private static async Task<string> ReceivePhotoIdAsync(FakeServerSocket server, string address)
    {
        var (setSource, _) = await ReceiveSetSourceAsync(server);
        Assert.Equal(address, (string)setSource["url"]!);
        return (string)setSource["id"]!;
    }

    private static Task SendForAsync(FakeServerSocket server, string id, string type, string members = "") =>
        server.SendAsync($$"""{"type":"{{type}}","id":"{{id}}"{{members}}}""");

    private static async Task AnswerAsync(FakeServerSocket server, string id, int seconds)
    {
        await SendForAsync(server, id, "result");
        await SendForAsync(server, id, "start");
        await SendForAsync(server, id, "prediction", $$""","prediction":{"seconds":{{seconds}}}""");
        await SendForAsync(server, id, "end", ""","reason":"eos","milliComputeUnits":1000""");
    }

    [Fact]
    public async Task Results_come_in_the_order_of_the_list_from_one_socket()
    {
        Photo[] photos = [Dog, Cat];
        var running = Client().RunAsync("eyepop.person:latest", photos, cancellationToken: TestCancellation);
        var server = await NextSocketWithPopAsync();
        var dogId = await ReceivePhotoIdAsync(server, "https://example.com/dog.jpg");
        var catId = await ReceivePhotoIdAsync(server, "https://example.com/cat.jpg");

        await AnswerAsync(server, catId, 2);
        await AnswerAsync(server, dogId, 1);
        var results = await running.WaitAsync(RealTimeLimit, TestCancellation);

        Assert.Equal(("photo-1", "photo-2"), (dogId, catId));
        Assert.Equal(photos, results.Select(result => (Photo)result.Source));
        Assert.Equal([1, 2], results.Select(result => result.Predictions.Single().Seconds));
        Assert.Equal("quit", await server.ReceiveCommandAsync());
        Assert.False(pipeline.OpenedAnother);
    }

    [Fact]
    public async Task A_failed_item_gives_a_result_with_its_error_and_the_list_end_sums_the_others()
    {
        Source[] sources = [Dog, Photo.FromFile("missing.jpg")];
        var events = new List<RunEvent>();
        var looping = Task.Run(async () =>
        {
            await foreach (var runEvent in Client().RunStreamingAsync("eyepop.person:latest", sources, TestCancellation))
                events.Add(runEvent);
        }, TestCancellation);
        var server = await NextSocketWithPopAsync();
        var dogId = await ReceivePhotoIdAsync(server, "https://example.com/dog.jpg");

        await AnswerAsync(server, dogId, 1);
        await looping.WaitAsync(RealTimeLimit, TestCancellation);

        var results = events.OfType<Result>().ToDictionary(result => result.Source);
        Assert.Null(results[sources[0]].Error);
        Assert.Equal(ErrorCode.FileUnreadable, results[sources[1]].Error!.Code);
        Assert.Empty(results[sources[1]].Predictions);
        var runEnd = Assert.IsType<RunEnd>(events[^1]);
        Assert.Equal((RunEndReason.Eos, 1.0), (runEnd.Reason, runEnd.ComputeUnits));
    }

    [Fact]
    public async Task A_photo_refused_as_queue_full_is_sent_again_once_another_finishes()
    {
        var reports = new Reports();
        var running = Client().RunAsync("eyepop.person:latest", [Dog, Cat], reports, TestCancellation);
        var server = await NextSocketWithPopAsync();
        var dogId = await ReceivePhotoIdAsync(server, "https://example.com/dog.jpg");
        var catId = await ReceivePhotoIdAsync(server, "https://example.com/cat.jpg");

        await SendForAsync(server, catId, "error", ""","error":"queue_full","message":"" """);
        await AnswerAsync(server, dogId, 1);
        var resentId = await ReceivePhotoIdAsync(server, "https://example.com/cat.jpg");
        await AnswerAsync(server, resentId, 2);
        var results = await running.WaitAsync(RealTimeLimit, TestCancellation);

        Assert.Equal("photo-3", resentId);
        Assert.All(results, result => Assert.Null(result.Error));
        Assert.Empty(reports.Statuses);
    }

    [Fact]
    public async Task A_refusal_that_no_item_could_survive_fails_the_whole_list()
    {
        var running = Client().RunAsync("eyepop.person:latest", [Dog, Cat], cancellationToken: TestCancellation);
        var server = await NextSocketWithPopAsync();
        var dogId = await ReceivePhotoIdAsync(server, "https://example.com/dog.jpg");
        await ReceivePhotoIdAsync(server, "https://example.com/cat.jpg");

        await SendForAsync(server, dogId, "error", ""","error":"ability_unavailable","message":"" """);

        var failure = await Assert.ThrowsAsync<EyePopException>(() => running.WaitAsync(RealTimeLimit, TestCancellation));
        Assert.Equal(ErrorCode.AbilityUnavailable, failure.Code);
    }

    private async Task<(FakeServerSocket Server, string DogId, string CatId, string BirdId)> ReceiveThreePhotosAsync()
    {
        var server = await NextSocketWithPopAsync();
        var dogId = await ReceivePhotoIdAsync(server, "https://example.com/dog.jpg");
        var catId = await ReceivePhotoIdAsync(server, "https://example.com/cat.jpg");
        var birdId = await ReceivePhotoIdAsync(server, "https://example.com/bird.jpg");
        return (server, dogId, catId, birdId);
    }

    private static Task RefuseAsync(FakeServerSocket server, string id, string error = ErrorCode.Unauthorized) =>
        SendForAsync(server, id, "error", $$""","error":"{{error}}","message":"" """);

    [Fact]
    public async Task A_refusal_after_a_result_without_an_error_keeps_it_and_the_unsent_photo_is_not_sent()
    {
        Photo[] photos = [Dog, Cat, Bird];
        var running = Client().RunAsync("eyepop.person:latest", photos, cancellationToken: TestCancellation);
        var (server, dogId, catId, birdId) = await ReceiveThreePhotosAsync();

        await RefuseAsync(server, birdId, "queue_full");
        await AnswerAsync(server, dogId, 1);
        var resentId = await ReceivePhotoIdAsync(server, "https://example.com/bird.jpg");
        await RefuseAsync(server, resentId, "queue_full");
        await RefuseAsync(server, catId);
        var results = await running.WaitAsync(RealTimeLimit, TestCancellation);

        Assert.Equal(photos, results.Select(result => (Photo)result.Source));
        Assert.Equal([null, ErrorCode.Unauthorized, ErrorCode.Unauthorized], results.Select(result => result.Error?.Code));
        Assert.Equal("quit", await server.ReceiveCommandAsync());
    }

    [Fact]
    public async Task A_running_photo_that_ends_after_a_refusal_keeps_its_result()
    {
        var results = new List<Result>();
        var refused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var looping = Task.Run(async () =>
        {
            await foreach (var runEvent in Client().RunStreamingAsync("eyepop.person:latest", [Dog, Cat, Bird], TestCancellation))
            {
                if (runEvent is not Result result)
                    continue;
                results.Add(result);
                if (result.Error is not null)
                    refused.TrySetResult();
            }
        }, TestCancellation);
        var (server, dogId, catId, birdId) = await ReceiveThreePhotosAsync();

        await AnswerAsync(server, dogId, 1);
        await RefuseAsync(server, catId);
        await refused.Task.WaitAsync(RealTimeLimit, TestCancellation);
        await AnswerAsync(server, birdId, 3);
        await looping.WaitAsync(RealTimeLimit, TestCancellation);

        var refusedResult = Assert.Single(results, result => result.Error is not null);
        Assert.Equal((3, ErrorCode.Unauthorized), (results.Count, refusedResult.Error!.Code));
    }

    [Fact]
    public async Task A_photo_that_ended_right_before_a_refusal_counts_as_worked()
    {
        var running = Client().RunAsync("eyepop.person:latest", [Dog, Cat], cancellationToken: TestCancellation);
        var server = await NextSocketWithPopAsync();
        var dogId = await ReceivePhotoIdAsync(server, "https://example.com/dog.jpg");
        var catId = await ReceivePhotoIdAsync(server, "https://example.com/cat.jpg");

        await SendForAsync(server, dogId, "end", ""","reason":"eos" """);
        await RefuseAsync(server, catId);
        var results = await running.WaitAsync(RealTimeLimit, TestCancellation);

        Assert.Equal([null, ErrorCode.Unauthorized], results.Select(result => result.Error?.Code));
    }

    [Fact]
    public async Task A_refusal_after_only_failed_items_fails_the_whole_list()
    {
        var running = Client().RunAsync("eyepop.person:latest", [Dog, Cat], cancellationToken: TestCancellation);
        var server = await NextSocketWithPopAsync();
        var dogId = await ReceivePhotoIdAsync(server, "https://example.com/dog.jpg");
        var catId = await ReceivePhotoIdAsync(server, "https://example.com/cat.jpg");

        await SendForAsync(server, dogId, "end", ""","reason":"error" """);
        await RefuseAsync(server, catId);

        var failure = await Assert.ThrowsAsync<EyePopException>(() => running.WaitAsync(RealTimeLimit, TestCancellation));
        Assert.Equal(ErrorCode.Unauthorized, failure.Code);
    }

    [Fact]
    public async Task A_livestream_refused_after_a_prediction_fails_alone_and_the_others_go_on()
    {
        var front = Media.FromUrl("rtsp://front-door");
        var back = Media.FromUrl("rtsp://back-door") with { MediaCacheSeconds = 60 };
        var events = new List<RunEvent>();
        var backFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var looping = Task.Run(async () =>
        {
            await foreach (var runEvent in Client().RunStreamingAsync("eyepop.person:latest", [front, back], TestCancellation))
            {
                events.Add(runEvent);
                if (runEvent is Result { Error: not null })
                    backFailed.TrySetResult();
            }
        }, TestCancellation);
        var servers = new Dictionary<string, FakeServerSocket>();
        for (var opened = 0; opened < 2; opened++)
        {
            var server = await NextSocketWithPopAsync();
            var (setSource, _) = await ReceiveSetSourceAsync(server);
            servers[(string)setSource["url"]!] = server;
        }
        var frontServer = servers["rtsp://front-door"];
        var backServer = servers["rtsp://back-door"];

        await SendForAsync(backServer, "source-1", "start", ""","mediaId":"recorded" """);
        await SendForAsync(backServer, "source-1", "usage", ""","milliComputeUnits":500""");
        await SendForAsync(backServer, "source-1", "prediction", ""","prediction":{"seconds":1}""");
        await SendForAsync(backServer, "source-1", "usage", ""","milliComputeUnits":800""");
        await RefuseAsync(backServer, "source-1");
        await backFailed.Task.WaitAsync(RealTimeLimit, TestCancellation);
        await AnswerAsync(frontServer, "source-1", 2);
        await looping.WaitAsync(RealTimeLimit, TestCancellation);

        var results = events.OfType<Result>().ToArray();
        var failed = Assert.Single(results, result => result.Error is not null);
        Assert.Equal((back, "recorded", 0.8), (failed.Source, failed.MediaId, failed.ComputeUnits));
        Assert.Contains(results, result => result.Source.Equals(front) && result.Predictions.Count == 1);
        var runEnd = Assert.IsType<RunEnd>(events[^1]);
        Assert.Equal((RunEndReason.Eos, 1.8), (runEnd.Reason, runEnd.ComputeUnits));
    }

    [Fact]
    public async Task A_prediction_counts_as_worked_before_its_photo_ends()
    {
        var results = new List<Result>();
        var refused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var looping = Task.Run(async () =>
        {
            await foreach (var runEvent in Client().RunStreamingAsync("eyepop.person:latest", [Dog, Cat], TestCancellation))
            {
                if (runEvent is not Result result)
                    continue;
                results.Add(result);
                refused.TrySetResult();
            }
        }, TestCancellation);
        var server = await NextSocketWithPopAsync();
        var dogId = await ReceivePhotoIdAsync(server, "https://example.com/dog.jpg");
        var catId = await ReceivePhotoIdAsync(server, "https://example.com/cat.jpg");

        await SendForAsync(server, dogId, "prediction", ""","prediction":{"seconds":1}""");
        await RefuseAsync(server, catId);
        await await Task.WhenAny(refused.Task, looping).WaitAsync(RealTimeLimit, TestCancellation);
        await SendForAsync(server, dogId, "end", ""","reason":"eos" """);
        await looping.WaitAsync(RealTimeLimit, TestCancellation);

        Assert.Equal([ErrorCode.Unauthorized, null], results.Select(result => result.Error?.Code));
    }

    [Fact]
    public async Task A_livestream_refused_after_a_prediction_keeps_the_waiting_photo_from_being_sent()
    {
        var camera = Media.FromUrl("rtsp://front-door");
        var results = new List<Result>();
        var cameraFailed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var looping = Task.Run(async () =>
        {
            await foreach (var runEvent in Client().RunStreamingAsync("eyepop.person:latest", [Cat, Bird, camera], TestCancellation))
            {
                if (runEvent is not Result result)
                    continue;
                results.Add(result);
                if (result.Source.Equals(camera) && result.Error is not null)
                    cameraFailed.TrySetResult();
            }
        }, TestCancellation);
        FakeServerSocket? photoServer = null, cameraServer = null;
        var photoIds = new Dictionary<string, string>();
        for (var opened = 0; opened < 2; opened++)
        {
            var server = await NextSocketWithPopAsync();
            var (setSource, _) = await ReceiveSetSourceAsync(server);
            if ((string)setSource["url"]! == camera.Address)
            {
                cameraServer = server;
                continue;
            }
            photoServer = server;
            photoIds[(string)setSource["url"]!] = (string)setSource["id"]!;
            var (secondSetSource, _) = await ReceiveSetSourceAsync(server);
            photoIds[(string)secondSetSource["url"]!] = (string)secondSetSource["id"]!;
        }

        await RefuseAsync(photoServer!, photoIds["https://example.com/bird.jpg"], "queue_full");
        await SendForAsync(cameraServer!, "source-1", "prediction", ""","prediction":{"seconds":1}""");
        await RefuseAsync(cameraServer!, "source-1");
        await cameraFailed.Task.WaitAsync(RealTimeLimit, TestCancellation);
        await AnswerAsync(photoServer!, photoIds["https://example.com/cat.jpg"], 2);
        await looping.WaitAsync(RealTimeLimit, TestCancellation);

        var bird = Assert.Single(results, result => result.Source.Equals(Bird));
        Assert.Equal(ErrorCode.Unauthorized, bird.Error?.Code);
        Assert.Equal("quit", await photoServer!.ReceiveCommandAsync());
    }

    [Fact]
    public async Task A_photo_waiting_to_retry_after_a_refusal_takes_that_error_without_reconnecting()
    {
        var openings = 0;
        var dependencies = eyePop.Dependencies() with
        {
            OpenWebSocket = (url, subprotocols, cancellationToken) => Interlocked.Increment(ref openings) == 1
                ? pipeline.OpenAsync(url, subprotocols, cancellationToken)
                : Task.FromException<WebSocket>(new WebSocketException()),
        };
        var client = new EyePopClient(null, dependencies);
        var results = new List<Result>();
        var refused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var looping = Task.Run(async () =>
        {
            await foreach (var runEvent in client.RunStreamingAsync("eyepop.person:latest", [Dog, Cat, Bird], TestCancellation))
            {
                if (runEvent is not Result result)
                    continue;
                results.Add(result);
                if (result.Error is not null)
                    refused.TrySetResult();
            }
            return true;
        }, TestCancellation);
        var (server, dogId, catId, _) = await ReceiveThreePhotosAsync();
        await AnswerAsync(server, dogId, 1);
        await RefuseAsync(server, catId);
        await refused.Task.WaitAsync(RealTimeLimit, TestCancellation);

        await server.CloseAsync("going_away");
        await eyePop.PassTimeUntilDoneAsync(looping).WaitAsync(RealTimeLimit, TestCancellation);

        var bird = Assert.Single(results, result => result.Source.Equals(Bird));
        Assert.Equal((ErrorCode.Unauthorized, 1), (bird.Error?.Code, openings));
    }

    [Fact]
    public async Task A_dropped_connection_resends_only_the_unfinished_photos()
    {
        var reports = new Reports();
        var running = Client().RunAsync("eyepop.person:latest", [Dog, Cat], reports, TestCancellation);
        var server = await NextSocketWithPopAsync();
        var dogId = await ReceivePhotoIdAsync(server, "https://example.com/dog.jpg");
        var catId = await ReceivePhotoIdAsync(server, "https://example.com/cat.jpg");
        await AnswerAsync(server, dogId, 1);
        await SendForAsync(server, catId, "prediction", ""","prediction":{"seconds":9}""");

        await server.CloseAsync("going_away");
        await reports.FirstStatus.WaitAsync(RealTimeLimit, TestCancellation);
        eyePop.Time.Advance(TimeSpan.FromSeconds(1));
        var reconnected = await NextSocketWithPopAsync();
        var resentId = await ReceivePhotoIdAsync(reconnected, "https://example.com/cat.jpg");
        await AnswerAsync(reconnected, resentId, 2);
        var results = await running.WaitAsync(RealTimeLimit, TestCancellation);

        Assert.Equal([1, 2], results.Select(result => result.Predictions.Single().Seconds));
        Assert.Equal("quit", await reconnected.ReceiveCommandAsync());
    }

    [Fact]
    public async Task A_group_goes_as_one_source_with_its_uploaded_members_back_to_back()
    {
        var group = Photo.FromGroup(
            Photo.FromBytes("abc"u8.ToArray()),
            Photo.FromUrl("https://example.com/cat.jpg"),
            Photo.FromUrl("file:///photos/dog.png")) with
        { Fps = "1/2" };
        var running = Client(openFile: _ => new MemoryStream("de"u8.ToArray()))
            .RunAsync("eyepop.person:latest", group, cancellationToken: TestCancellation);
        var server = await NextSocketWithPopAsync();

        var (setSource, media) = await ReceiveSetSourceAsync(server);
        await AnswerAsync(server, "photo-1", 1);
        var result = await running.WaitAsync(RealTimeLimit, TestCancellation);

        var expected = JsonNode.Parse(
            """
            [{"upload":{"contentType":"image/*","bytes":3}},
             {"url":"https://example.com/cat.jpg"},
             {"upload":{"contentType":"image/png","bytes":2}}]
            """);
        Assert.True(JsonNode.DeepEquals(expected, setSource["group"]), setSource.ToJsonString());
        Assert.Equal("1/2", (string)setSource["fps"]!);
        Assert.Equal("abcde", Encoding.UTF8.GetString(media));
        Assert.Same(group, result.Source);
    }

    [Fact]
    public async Task The_end_of_a_list_sums_the_frames_skipped_of_its_livestreams()
    {
        Source[] sources = [Media.FromUrl("rtsp://front-door"), Media.FromUrl("rtsp://back-door"), Dog];
        var reading = Client().RunStreamingAsync("eyepop.person:latest", sources, TestCancellation).ToListAsync(TestCancellation).AsTask();

        for (var opened = 0; opened < sources.Length; opened++)
        {
            var server = await NextSocketWithPopAsync();
            var (setSource, _) = await ReceiveSetSourceAsync(server);
            var id = (string)setSource["id"]!;
            await SendForAsync(server, id, "start");
            var end = id == "source-1"
                ? ""","reason":"preempted","droppedFrames":2"""
                : ""","reason":"eos" """;
            await SendForAsync(server, id, "end", end);
        }
        var events = await reading.WaitAsync(RealTimeLimit, TestCancellation);

        var runEnd = Assert.IsType<RunEnd>(events[^1]);
        Assert.Equal(4, runEnd.DroppedFrames);
    }

    [Fact]
    public async Task A_livestream_of_a_list_that_fails_keeps_its_media_id_and_its_skipped_frames()
    {
        Source[] sources = [Media.FromUrl("rtsp://front-door") with { MediaCacheSeconds = 60 }];
        var reading = Client().RunStreamingAsync("eyepop.person:latest", sources, TestCancellation).ToListAsync(TestCancellation).AsTask();
        var server = await NextSocketWithPopAsync();

        await ReceiveSetSourceAsync(server);
        await SendForAsync(server, "source-1", "start", ""","mediaId":"recorded" """);
        await SendForAsync(server, "source-1", "end", ""","reason":"error","droppedFrames":4""");
        var events = await reading.WaitAsync(RealTimeLimit, TestCancellation);

        var result = Assert.Single(events.OfType<Result>());
        Assert.Equal((ErrorCode.SourceFailed, "recorded"), (result.Error!.Code, result.MediaId));
        Assert.Equal(4, Assert.IsType<RunEnd>(events[^1]).DroppedFrames);
    }

    [Theory]
    [InlineData("preempted", ErrorCode.Stopped)]
    [InlineData("error", ErrorCode.SourceFailed)]
    public async Task A_photo_of_a_list_that_ends_early_keeps_its_media_id(string reason, string code)
    {
        var recorded = Dog with { MediaCacheSeconds = 60 };
        var running = Client().RunAsync("eyepop.person:latest", [recorded], cancellationToken: TestCancellation);
        var server = await NextSocketWithPopAsync();

        await ReceiveSetSourceAsync(server);
        await SendForAsync(server, "photo-1", "start", ""","mediaId":"recorded" """);
        await SendForAsync(server, "photo-1", "end", $$""","reason":"{{reason}}","milliComputeUnits":1000""");
        var results = await running.WaitAsync(RealTimeLimit, TestCancellation);

        var result = Assert.Single(results);
        Assert.Equal((code, "recorded", 1.0), (result.Error!.Code, result.MediaId, result.ComputeUnits));
    }

    public static TheoryData<Photo> RecordedPhotos => new(
        Photo.FromAsset("asset-1") with { MediaCacheSeconds = 60 },
        Photo.FromBytes([1]) with { MediaCacheSeconds = 60 },
        Photo.FromBytes([1]) with { Dataset = new Dataset { Uuid = "dataset-1" } });

    [Theory]
    [MemberData(nameof(RecordedPhotos))]
    public async Task A_photo_that_records_has_its_media_id_on_its_result(Photo recorded)
    {
        var running = Client().RunAsync("eyepop.person:latest", recorded, cancellationToken: TestCancellation);
        var server = await NextSocketWithPopAsync();

        var (setSource, _) = await ReceiveSetSourceAsync(server);
        await SendForAsync(server, "photo-1", "start", ""","mediaId":"recorded" """);
        await SendForAsync(server, "photo-1", "end", ""","reason":"eos" """);
        var result = await running.WaitAsync(RealTimeLimit, TestCancellation);

        Assert.Equal(recorded.MediaCacheSeconds, (long?)setSource["mediaCacheSeconds"]);
        Assert.Equal(recorded.Dataset?.Uuid, (string?)setSource["dataset"]?["uuid"]);
        Assert.Equal("recorded", result.MediaId);
    }

    [Fact]
    public async Task An_asset_goes_by_its_id_over_its_own_socket()
    {
        var asset = Photo.FromAsset("asset-1");
        var running = Client().RunAsync("eyepop.person:latest", asset, cancellationToken: TestCancellation);
        var server = await NextSocketWithPopAsync();

        var (setSource, _) = await ReceiveSetSourceAsync(server);
        await AnswerAsync(server, "photo-1", 1);
        var result = await running.WaitAsync(RealTimeLimit, TestCancellation);

        Assert.Equal("asset-1", (string)setSource["assetUuid"]!);
        Assert.Equal(1.0, result.ComputeUnits);
        Assert.Empty(eyePop.Photos);
    }
}
