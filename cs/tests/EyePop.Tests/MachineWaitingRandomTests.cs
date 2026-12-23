using Xunit;

namespace EyePop.Tests;

public class MachineWaitingRandomTests
{
    private const int Seeds = 2000;
    private const int RepeatedAnswerSeeds = 500;

    // Repeated answers, and overloaded for a waiter that is not being sent, are answers a server never gives. The list may
    // then legitimately wait on nothing the other properties know of, so only the duplicate send is checked for them.
    [Theory]
    [InlineData(false, Seeds)]
    [InlineData(true, RepeatedAnswerSeeds)]
    public void The_waiting_list_keeps_its_invariants(bool repeatsAnswers, int seeds)
    {
        Func<RandomWaitingRun, string?>[] invariants = repeatsAnswers
            ? [WaitingInvariants.NoSetSourceSentTwice]
            : [WaitingInvariants.NeverStranded, WaitingInvariants.FirstInFirstOut, WaitingInvariants.NoSetSourceSentTwice];
        for (var seed = 1; seed <= seeds; seed++)
        {
            foreach (var invariant in invariants) new RandomWaitingRun(seed, repeatsAnswers, invariant).Go();
        }
    }
}
