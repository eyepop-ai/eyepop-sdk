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
}
