using Xunit;

namespace EyePop.Tests;

/// <summary>
/// Random event sequences through the pure core, one test per property. Each runs every seed and reports the first
/// seed that breaks the property with the events that led there, so the failure can be replayed.
/// </summary>
public class MachineWaitingRandomTests
{
    private const int Seeds = 2000;
    private const int RepeatedAnswerSeeds = 500;

    private static void RunSeeds(int count, bool repeatsAnswers, Func<RandomWaitingRun, string?> violation)
    {
        for (var seed = 1; seed <= count; seed++)
        {
            new RandomWaitingRun(seed, repeatsAnswers, violation).Go();
        }
    }

    [Fact]
    public void The_waiting_list_is_never_stranded() =>
        RunSeeds(Seeds, repeatsAnswers: false, WaitingInvariants.NeverStranded);

    [Fact]
    public void Sources_the_server_never_accepted_stay_in_the_order_they_joined_the_waiting_list() =>
        RunSeeds(Seeds, repeatsAnswers: false, WaitingInvariants.FirstInFirstOut);

    [Fact]
    public void No_setSource_is_sent_twice_on_a_socket() =>
        RunSeeds(Seeds, repeatsAnswers: false, WaitingInvariants.NoSetSourceSentTwice);

    // Answers a server never gives: repeated ones, and overloaded for a waiter that is not being sent. The list may then
    // legitimately wait on nothing the other properties know of, so only the duplicate send is checked.
    [Fact]
    public void No_setSource_is_sent_twice_on_a_socket_when_the_server_repeats_answers() =>
        RunSeeds(RepeatedAnswerSeeds, repeatsAnswers: true, WaitingInvariants.NoSetSourceSentTwice);
}
