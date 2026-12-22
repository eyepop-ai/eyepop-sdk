from collections.abc import Callable

import pytest
from waiting_run import Server, WaitingRun, out_of_order, sent_twice, stranded

SEEDS = 300


@pytest.mark.parametrize(
    ("violation", "server"),
    [
        pytest.param(stranded, Server.LEGAL, id="is never stranded"),
        pytest.param(out_of_order, Server.LEGAL, id="keeps newcomers in order"),
        pytest.param(sent_twice, Server.LEGAL, id="sends no source twice"),
        # The list may then wait on nothing the other properties know of.
        pytest.param(sent_twice, Server.REPEATS_ANSWERS, id="sends no source twice on repeats"),
    ],
)
def test_the_waiting_list_whatever_happens(
    violation: Callable[[WaitingRun], str | None], server: Server
):
    for seed in range(SEEDS):
        for run in WaitingRun(seed, server).go():
            wrong = violation(run)
            assert wrong is None, f"seed {seed}: {wrong}\n" + "\n".join(run.log)
