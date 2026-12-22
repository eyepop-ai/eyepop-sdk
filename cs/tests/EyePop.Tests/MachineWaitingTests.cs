using EyePop.Core;
using EyePop.Protocol;
using Xunit;

namespace EyePop.Tests;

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
    public void The_longest_wait_bound_does_not_overflow()
    {
        var session = new Session(State.Initial(new Settings { WaitBound = TimeSpan.MaxValue }))
            .Feed(new Input.SetPop(new Protocol.Pop([])))
            .Exchanged(TimeSpan.FromHours(1))
            .Open(advanceSeconds: 1)
            .Heard(new Result("1"));
        var id = session.SetSource(Session.Url());

        session.Heard(new Protocol.ErrorMessage("queue_full", "full", id), advanceSeconds: 1);

        Assert.Single(session.State.Waiting.Waiters);
    }

    [Fact]
    public void A_queued_message_is_written_with_its_position_and_the_number_waiting()
    {
        Assert.Equal("""{"position":2,"waiting":5,"type":"queued"}""", new QueuedMessage(2, 5).ToJson().ToJsonString());
    }

    [Fact]
    public void A_cancelled_waiting_source_leaves_the_waiting_count_of_the_state()
    {
        var session = Session.Opened();
        var id = session.SetSource(Session.Url());
        session.Heard(new Protocol.ErrorMessage("queue_full", "full", id));
        Assert.Single(session.State.Waiting.Waiters);

        session.Feed(new Input.StopSource(id));

        Assert.Empty(session.State.Waiting.Waiters);
        Assert.Empty(session.State.Timers.Armed);
    }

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
    public void A_source_sent_again_that_is_cancelled_and_ends_before_it_is_answered_lets_the_head_go()
    {
        var (session, resent, waiter) = WaiterBehindAResentSource();
        session.Feed(new Input.StopSource(resent));

        session.Heard(new Protocol.EndMessage(resent, Protocol.EndMessageReason.Stopped));

        Assert.Contains(session.Sent(), m => (string)m["id"]! == waiter);
    }

    private static (Session Session, string Head, string Behind) HeadBeingSentWithOneBehindIt()
    {
        var session = Session.Opened();
        var head = session.SetSource(Session.Url());
        session.Heard(new Protocol.ErrorMessage("queue_full", "full", head));
        var behind = session.SetSource(Session.Url());
        session.Elapsed(new TimerKind.Waiting(), advanceSeconds: 10);
        Assert.Equal(head, session.State.Waiting.Probe);
        return (session, head, behind);
    }

    [Fact]
    public void A_refusal_for_a_source_behind_the_head_being_sent_changes_nothing()
    {
        var (session, head, behind) = HeadBeingSentWithOneBehindIt();
        var before = session.State;

        session.Heard(new Protocol.ErrorMessage("queue_full", "full", behind));

        Assert.Equal(head, session.State.Waiting.Probe);
        Assert.Equal(before.Waiting, session.State.Waiting);
        Assert.Equal(before.Timers.Armed, session.State.Timers.Armed);
    }

    [Fact]
    public void A_preempting_source_ends_a_waiting_source_that_was_cancelled_stopped_not_preempted()
    {
        var (session, head, behind) = HeadBeingSentWithOneBehindIt();
        session.Feed(new Input.StopSource(head));

        session.Feed(new Input.SetSource(new Source(new Media.Url("https://example.com/b.jpg"), new SourceOptions { Preempt = true })));

        var ends = session.Of<Output.Deliver>().Where(d => d.RunId == head).Select(d => ((EndMessage)d.Message).Reason);
        Assert.Equal(new[] { EndMessageReason.Stopped }, ends);
        Assert.Single(session.Of<Output.CloseRun>(), c => c.RunId == head);
        Assert.Single(session.Of<Output.CloseRun>(), c => c.RunId == behind);
    }
}
