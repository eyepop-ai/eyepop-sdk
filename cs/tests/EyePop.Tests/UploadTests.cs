using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

public class UploadTests
{
    private const int EightMiB = 8 * 1024 * 1024;

    private static int Kind(Output.Send send) => ((BinaryFrame)send.Frame).Bytes.Span[0];

    [Fact]
    public void Bytes_of_8_MiB_or_less_go_as_one_combined_frame()
    {
        var session = Session.Opened();

        session.SetSource(Session.UploadOf(Session.Bytes(EightMiB)));

        var send = Assert.Single(session.Of<Output.Send>());
        Assert.Equal(0x02, Kind(send));
        Assert.Empty(session.Of<Output.ReadUpload>());
    }

    [Fact]
    public void Bytes_of_one_more_than_8_MiB_are_chunked_so_the_header_goes_as_text_and_nothing_is_read_before_credit()
    {
        var session = Session.Opened();

        var id = session.SetSource(Session.UploadOf(Session.Bytes(EightMiB + 1)));

        var header = Assert.Single(session.Sent());
        Assert.Equal(id, header["id"]!.GetValue<string>());
        Assert.Equal("image/jpeg", header["upload"]!["contentType"]!.GetValue<string>());
        Assert.Empty(session.Of<Output.ReadUpload>());
    }

    [Fact]
    public void A_stream_of_known_length_within_8_MiB_is_read_whole_then_sent_combined()
    {
        var session = Session.Opened();
        var content = UploadContent.FromStream(() => new MemoryStream(), 10);

        session.SetSource(Session.UploadOf(content));
        var read = Assert.Single(session.Of<Output.ReadUpload>());
        Assert.Empty(session.Sent());
        Assert.Equal(10, read.Count);
        Assert.True(read.Whole);

        session.Feed(Session.Reply(read, new byte[10], true));
        Assert.Equal(0x02, Kind(Assert.Single(session.Of<Output.Send>())));
    }

    [Fact]
    public void A_stream_of_unknown_length_is_chunked()
    {
        var session = Session.Opened();

        session.SetSource(Session.UploadOf(UploadContent.FromStream(() => new MemoryStream())));

        Assert.Equal("setSource", session.Sent().Single()["type"]!.GetValue<string>());
        Assert.Empty(session.Of<Output.ReadUpload>());
    }

    private static (Session, string) Chunked()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.UploadOf(UploadContent.FromStream(() => new MemoryStream())));
        return (session, id);
    }

    [Fact]
    public void Credit_is_spent_in_chunks_of_at_most_64_KiB_and_the_last_read_sends_uploaded()
    {
        var (session, id) = Chunked();

        session.Heard(new Send(id, 100_000));
        var first = Assert.Single(session.Of<Output.ReadUpload>());
        Assert.Equal(65_536, first.Count);

        session.Feed(Session.Reply(first, new byte[65_536], false));
        Assert.Equal(1, Kind(Assert.Single(session.Of<Output.Send>())));
        var second = Assert.Single(session.Of<Output.ReadUpload>());
        Assert.Equal(34_464, second.Count);

        session.Feed(Session.Reply(second, new byte[100], true));
        Assert.Equal(1, Kind(session.Of<Output.Send>().First()));
        var uploaded = session.Sent().Single();
        Assert.Equal("uploaded", uploaded["type"]!.GetValue<string>());
        Assert.Equal(id, uploaded["id"]!.GetValue<string>());
        Assert.Null(uploaded["member"]);
    }

    [Fact]
    public void No_read_is_asked_while_the_credit_is_spent()
    {
        var (session, id) = Chunked();
        session.Heard(new Send(id, 10));
        var read = Assert.Single(session.Of<Output.ReadUpload>());

        session.Feed(Session.Reply(read, new byte[10], false));

        Assert.Empty(session.Of<Output.ReadUpload>());
    }

    [Fact]
    public void A_credit_message_resumes_reading_after_the_credit_was_spent()
    {
        var (session, id) = Chunked();
        session.Heard(new Send(id, 10));
        session.Feed(Session.Reply(Assert.Single(session.Of<Output.ReadUpload>()), new byte[10], false));

        session.Heard(new Credit(id, 20));

        Assert.Equal(20, Assert.Single(session.Of<Output.ReadUpload>()).Count);
    }

    [Fact]
    public void A_credit_for_a_member_outside_the_int_range_matches_no_upload()
    {
        var (session, id) = GroupOfTen();

        // 2^32 truncates to member 0 under an unchecked int cast.
        session.Heard(new Credit(id, 20, Member: 4294967296));

        Assert.Empty(session.Of<Output.ReadUpload>());
    }

    [Fact]
    public void A_final_empty_read_sends_uploaded_without_an_empty_chunk()
    {
        var (session, id) = Chunked();
        session.Heard(new Send(id, 10));
        var read = Assert.Single(session.Of<Output.ReadUpload>());

        session.Feed(Session.Reply(read, Array.Empty<byte>(), true));

        Assert.DoesNotContain(session.Of<Output.Send>(), s => s.Frame is BinaryFrame);
        Assert.Equal("uploaded", session.Sent().Single()["type"]!.GetValue<string>());
    }

    [Fact]
    public void Only_one_upload_reads_at_a_time_and_the_next_starts_when_the_first_is_uploaded()
    {
        var session = Session.Opened();
        var first = session.SetSource(Session.UploadOf(UploadContent.FromStream(() => new MemoryStream())));
        var second = session.SetSource(Session.UploadOf(UploadContent.FromStream(() => new MemoryStream())));

        session.Heard(new Send(second, 100));
        Assert.Empty(session.Of<Output.ReadUpload>());

        session.Heard(new Send(first, 100));
        var read = Assert.Single(session.Of<Output.ReadUpload>());
        Assert.Equal(first, read.Id);

        session.Feed(Session.Reply(read, new byte[5], true));
        var next = Assert.Single(session.Of<Output.ReadUpload>());
        Assert.Equal(second, next.Id);
    }

    private static (Session, string) MixedGroup()
    {
        var session = Session.Opened();
        var group = new Media.Group(new Media.Member[]
        {
            new Media.Upload("image/png", UploadContent.FromBytes(new byte[2048])),
            new Media.Url("https://example.com/a.jpg"),
            new Media.Upload("image/jpeg", UploadContent.FromStream(() => new MemoryStream())),
        });
        return (session, session.SetSource(new Source(group)));
    }

    [Fact]
    public void A_group_sends_one_header_describing_each_member()
    {
        var (session, _) = MixedGroup();

        var members = Assert.Single(session.Sent())["group"]!.AsArray();
        Assert.Equal("image/png", members[0]!["upload"]!["contentType"]!.GetValue<string>());
        Assert.Equal("https://example.com/a.jpg", members[1]!["url"]!.GetValue<string>());
        Assert.Equal("image/jpeg", members[2]!["upload"]!["contentType"]!.GetValue<string>());
    }

    [Fact]
    public void A_group_gives_no_upload_member_a_length()
    {
        var (session, _) = MixedGroup();

        var members = Assert.Single(session.Sent())["group"]!.AsArray();
        Assert.Null(members[0]!["upload"]!["bytes"]);
        Assert.Null(members[2]!["upload"]!["bytes"]);
    }

    [Fact]
    public void A_group_reads_an_upload_member_only_when_it_is_next_by_member_index()
    {
        var (session, id) = MixedGroup();

        session.Heard(new Send(id, 1000, 2));
        Assert.Empty(session.Of<Output.ReadUpload>());

        session.Heard(new Send(id, 3000, 0));
        Assert.Equal(0, Assert.Single(session.Of<Output.ReadUpload>()).Member);
    }

    [Fact]
    public void A_group_moves_to_the_next_upload_member_once_the_first_is_uploaded()
    {
        var (session, id) = MixedGroup();
        session.Heard(new Send(id, 1000, 2));
        session.Heard(new Send(id, 3000, 0));
        var first = Assert.Single(session.Of<Output.ReadUpload>());

        session.Feed(Session.Reply(first, new byte[2048], true));

        Assert.Equal(0, session.Sent().Single()["member"]!.GetValue<int>());
        var next = Assert.Single(session.Of<Output.ReadUpload>());
        Assert.Equal(2, next.Member);
        Assert.Equal(1000, next.Count);
    }

    [Fact]
    public void An_ended_source_stops_its_upload_and_a_read_that_was_already_in_flight_is_ignored()
    {
        var (session, id) = Chunked();
        session.Heard(new Send(id, 100));
        var read = Assert.Single(session.Of<Output.ReadUpload>());
        session.Heard(new End(id, EndReason.Error));

        session.Feed(Session.Reply(read, new byte[5], false));

        Assert.Empty(session.Out);
    }

    [Fact]
    public void After_a_reconnect_the_upload_starts_again_from_the_header_with_no_credit()
    {
        var (session, id) = Chunked();
        session.Heard(new Send(id, 100));
        var stale = Assert.Single(session.Of<Output.ReadUpload>());
        session.Fail(new Failure.SocketClosed(1001, null));
        session.Open();

        var resent = session.Sent().Single(m => m["id"]!.GetValue<string>() == id);
        Assert.Equal("image/jpeg", resent["upload"]!["contentType"]!.GetValue<string>());
        Assert.Empty(session.Of<Output.ReadUpload>());

        session.Feed(Session.Reply(stale, new byte[5], false));
        Assert.Empty(session.Out);
    }

    private static (Session, string) GroupOfTen()
    {
        var session = Session.Opened();
        var group = new Media.Group(new Media.Member[] { new Media.Upload("image/png", UploadContent.FromBytes(new byte[10])) });
        return (session, session.SetSource(new Source(group)));
    }

    [Fact]
    public void An_upload_of_known_length_sends_uploaded_when_the_bytes_sent_reach_the_length_even_if_the_credit_is_spent()
    {
        var (session, id) = GroupOfTen();
        session.Heard(new Send(id, 10, 0));
        var read = Assert.Single(session.Of<Output.ReadUpload>());
        Assert.Equal(10, read.Count);

        session.Feed(Session.Reply(read, new byte[10], false));

        Assert.Equal("uploaded", session.Sent().Single()["type"]!.GetValue<string>());
        Assert.Empty(session.Of<Output.ReadUpload>());
    }

    [Fact]
    public void A_read_is_never_asked_for_more_than_the_bytes_left_of_a_known_length()
    {
        var (session, id) = GroupOfTen();

        session.Heard(new Send(id, 1000, 0));

        Assert.Equal(10, Assert.Single(session.Of<Output.ReadUpload>()).Count);
    }

    /// <summary>One way a source leaves, named for the theory's report.</summary>
    public sealed class Departure
    {
        private readonly string _name;
        private readonly Action<Session, string> _leave;

        internal Departure(string name, Action<Session, string> leave) => (_name, _leave) = (name, leave);

        internal void Of(Session session, string id) => _leave(session, id);

        public override string ToString() => _name;
    }

    public static TheoryData<Departure> WaysTheCurrentUploadGoesAway => new()
    {
        new Departure("stopped", (session, id) => session.Feed(new Input.StopSource(id))),
        new Departure("ended", (session, id) => session.Heard(new End(id, EndReason.Stopped))),
        new Departure("rejected", (session, id) => session.Heard(new ErrorMessage("invalid_request", "no", id))),
        new Departure("overloaded", (session, id) => session.Heard(new ErrorMessage("overloaded", "busy", id))),
    };

    [Theory]
    [MemberData(nameof(WaysTheCurrentUploadGoesAway))]
    public void When_the_current_upload_goes_away_the_next_credited_upload_starts_reading(Departure departure)
    {
        var session = Session.Opened();
        var a = session.SetSource(new Source(new Media.Upload("image/jpeg", UploadContent.FromStream(() => new MemoryStream())), new SourceOptions(Live: true)));
        var b = session.SetSource(Session.UploadOf(UploadContent.FromStream(() => new MemoryStream())));
        session.Heard(new Send(b, 100));
        Assert.Empty(session.Of<Output.ReadUpload>());

        departure.Of(session, a);

        Assert.Equal(b, Assert.Single(session.Of<Output.ReadUpload>()).Id);
    }

    [Fact]
    public void An_answer_to_a_read_of_an_earlier_send_of_the_source_is_not_credited_to_the_new_send()
    {
        var (session, id) = Chunked();
        session.Heard(new Send(id, 100));
        var stale = Assert.Single(session.Of<Output.ReadUpload>());
        session.Heard(new ErrorMessage("overloaded", "busy", id));
        session.Elapsed(new TimerKind.Resend(id));
        session.Heard(new Send(id, 100));
        var fresh = Assert.Single(session.Of<Output.ReadUpload>());
        Assert.NotEqual(stale.Token, fresh.Token);
        Assert.Equal(stale.Epoch, fresh.Epoch);

        session.Feed(Session.Reply(stale, new byte[5], false));
        Assert.Empty(session.Out);

        session.Feed(Session.Reply(fresh, new byte[5], false));
        Assert.Single(session.Of<Output.Send>());
    }
}
