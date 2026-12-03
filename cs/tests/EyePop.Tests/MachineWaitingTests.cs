using EyePop.Core;
using Xunit;

namespace EyePop.Tests;

// The rules of the waiting list are scenarios in protocol/examples; these cover what a fixture does not state.
public class MachineWaitingTests
{
    [Fact]
    public void The_waiting_list_holds_256_sources_and_a_finite_one_waits_15_minutes_without_progress_by_default()
    {
        var settings = new Settings();

        Assert.Equal(256, settings.WaitingLimit);
        Assert.Equal(TimeSpan.FromMinutes(15), settings.WaitBound);
    }

    [Fact]
    public void A_queued_message_is_written_with_its_position_and_the_number_waiting()
    {
        Assert.Equal("""{"position":2,"waiting":5,"type":"queued"}""", new Queued(2, 5).ToJson().ToJsonString());
    }

    [Fact]
    public void A_cancelled_waiting_source_leaves_the_waiting_count_of_the_state()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.Url());
        session.Heard(new Protocol.ErrorMessage("queue_full", "full", id));
        Assert.Single(session.State.Waiting);

        session.Feed(new Input.StopSource(id));

        Assert.Empty(session.State.Waiting);
        Assert.Empty(session.State.Timers);
    }

    // Two sources are sent; the second is refused and waits; the socket drops and the first is sent again, unanswered.
    private static (Session Session, string Resent, string Waiter) WaiterBehindAResentSource()
    {
        var session = Session.Opened();
        var resent = session.SetSource(Session.Url());
        var waiter = session.SetSource(Session.Url());
        session.Heard(new Protocol.ErrorMessage("queue_full", "full", waiter));
        session.Fail(new Failure.SocketClosed(1001, null));
        session.Exchanged(TimeSpan.FromHours(1));
        session.Open();
        Assert.Contains(session.Sent(), m => Frames.Type(m) == "setSource" && (string)m["id"]! == resent);
        return (session, resent, waiter);
    }

    [Fact]
    public void A_source_sent_again_that_is_rejected_before_it_is_answered_lets_the_head_go()
    {
        var (session, resent, waiter) = WaiterBehindAResentSource();

        session.Heard(new Protocol.ErrorMessage("invalid_request", "bad", resent));

        Assert.Contains(session.Sent(), m => (string)m["id"]! == waiter);
    }

    [Fact]
    public void A_source_sent_again_that_is_cancelled_and_ends_before_it_is_answered_lets_the_head_go()
    {
        var (session, resent, waiter) = WaiterBehindAResentSource();
        session.Feed(new Input.StopSource(resent));

        session.Heard(new Protocol.End(resent, Protocol.EndReason.Stopped));

        Assert.Contains(session.Sent(), m => (string)m["id"]! == waiter);
    }

    [Fact]
    public void A_head_refused_with_overloaded_and_then_with_queue_full_is_sent_again_when_its_backoff_runs_out()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.Url());
        session.Heard(new Protocol.ErrorMessage("queue_full", "full", id));
        session.Elapsed(new TimerKind.Waiting());
        session.Heard(new Protocol.ErrorMessage("overloaded", "busy", id));
        session.Elapsed(new TimerKind.Resend(id));
        session.Heard(new Protocol.ErrorMessage("queue_full", "full", id));

        session.Elapsed(new TimerKind.Waiting());

        Assert.Contains(session.Sent(), m => (string)m["id"]! == id);
    }
}
