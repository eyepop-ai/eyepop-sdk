package eyepop

import "time"

func (t *transition) connect() {
	t.state.series = beginSeries(t.now.elapsed)
	t.requestSocket()
}

func (t *transition) requestSocket() {
	t.state.phase = phaseConnecting
	t.state.epoch++
	t.emit(connectOutput{t.state.epoch, t.state.credential.tokenUse(t.now.wall, t.state.settings.tokenMargin)})
}

func (backoffTimer) elapse(t *transition) {
	if t.state.phase == phaseBackingOff {
		t.requestSocket()
	}
}

func (openedInput) apply(t *transition) {
	if t.state.phase != phaseConnecting {
		return
	}
	t.state.phase = phaseOpen
	t.state.listening = listening{}
	t.state.series = t.state.series.opened(t.now.elapsed)
	t.state.waiting = t.state.waiting.reopened()
	t.emit(acceptOutput{t.state.epoch})
	t.resendCommands()
	t.resendSources()
	// The wait bound counts the time spent reconnecting, like the give-up limit.
	t.expireWaiting()
	t.trySendHead()
	if t.state.series.afterFailure {
		for _, s := range t.state.sources {
			t.deliver(s.id, ReconnectedMessage{})
		}
	}
	t.state.series = t.state.series.recovered()
}

func (t *transition) resendCommands() {
	t.state.pending = removed(t.state.pending, func(p pendingCommand) bool { return p.origin == fromReconnect })
	if t.state.appliedPop != nil {
		again := *t.state.appliedPop
		again.ID = t.newID()
		t.state.pending = inserted(t.state.pending, 0, pendingCommand{id: again.ID, command: again, origin: fromReconnect})
	}
	for _, pending := range t.state.pending {
		t.send(pending.command)
	}
}

func (t *transition) resendSources() {
	for _, s := range t.state.sources {
		switch {
		// Also the head of the waiting list, when it was cancelled while it was out.
		case s.isStopping():
			t.endStopped(s)
		case !t.state.waiting.contains(s.id):
			t.start(s, sentAgain)
		}
	}
}

func (in failedInput) apply(t *transition) {
	if t.state.phase == phaseOpen || t.state.phase == phaseConnecting {
		t.fail(in.failure)
	}
}

func (t *transition) fail(f failure) {
	_, popPending := t.findPending(pendingCommand.setsPop)
	f.classify(circumstances{
		popPending:     popPending,
		upgradeRetried: t.state.series.upgradeRetried,
		hasWork:        len(t.state.sources) > 0 || len(t.state.pending) > 0,
	}).carryOut(t)
}

func (v retry) carryOut(t *transition) {
	t.reconnect(v.cause, func(attempt int) time.Duration {
		return reconnectDelay(attempt, t.now.random, v.floor, t.state.settings)
	})
}

func (v retryWithNewToken) carryOut(t *transition) {
	t.state.credential = t.state.credential.owingExchange()
	if v.reason == upgradeRefused {
		t.state.series = t.state.series.retryingUpgrade()
	}
	t.reconnect(v.cause, func(attempt int) time.Duration {
		return reconnectDelayFirstAtOnce(attempt, t.now.random, 0, t.state.settings)
	})
}

func (v terminal) carryOut(t *transition) { t.giveUp(v.cause, socketFailed) }

func (idleClose) carryOut(t *transition) { t.goIdle(socketFailed, serverClosedIdleSocket{}) }

func (v popStopped) carryOut(t *transition) {
	stopped, _ := t.findPending(pendingCommand.setsPop)
	if stopped.origin == fromReconnect {
		t.stopForPop(v.cause, socketFailed)
		return
	}
	t.commandRefused(stopped, v.cause)
	retry{cause: v.cause}.carryOut(t)
}

func (t *transition) reconnect(cause *sdkError, delayAfter func(attempt int) time.Duration) {
	attempt, startedAt := t.currentSeries()
	delay := delayAfter(attempt)
	t.state.phase = phaseConnecting
	t.state.series = t.state.series.counted(attempt, startedAt).socketLost()
	t.state.uploads = t.state.uploads.cleared()
	t.state.waiting = t.state.waiting.withoutProbe()
	t.stopAwaitingResends()
	if t.isPastGiveUp(startedAt) && !t.hasLiveSource() {
		t.giveUp(cause, socketFailed)
		return
	}

	t.state.diagnostics = t.state.diagnostics.reconnecting(cause)
	t.cancelTimers()
	t.emit(closeSocketOutput{})
	if t.isPastGiveUp(startedAt) {
		t.endFiniteSources(cause)
	}
	for _, s := range t.state.sources {
		t.deliver(s.id, ReconnectingMessage{Cause: cause.cause(), Attempt: int64(attempt) + 1, Delay: delay.Milliseconds()})
	}
	if delay > 0 {
		t.state.phase = phaseBackingOff
		t.arm(backoffTimer{}, delay)
	} else {
		t.requestSocket()
	}
}

// The timer of a resend goes with the socket, so its source waits for the next socket like any other.
func (t *transition) stopAwaitingResends() {
	t.state.sources = changed(t.state.sources, func(s *openSource) {
		if s.send == awaitingResend {
			s.send = sent
		}
	})
}

func (t *transition) hasLiveSource() bool {
	for _, s := range t.state.sources {
		if s.source.isLive() {
			return true
		}
	}
	return false
}

func (t *transition) endFiniteSources(cause *sdkError) {
	for _, s := range t.state.sources {
		if !s.source.isLive() {
			t.endRun(s, runFailed{cause})
			t.forgetSource(s.id)
		}
	}
}

// giveUp ends everything that is open with the cause. The Pipeline stays usable: its next command opens a socket.
func (t *transition) giveUp(cause *sdkError, socket socketCondition) {
	for _, s := range t.state.sources {
		t.endRun(s, runFailed{cause})
	}
	t.failPendingCommands(cause)
	t.goIdle(socket, gaveUp{cause})
	t.state.diagnostics = t.state.diagnostics.failed(cause)
}

func (quitInput) apply(t *transition) {
	if t.state.phase == phaseClosed {
		return
	}
	if t.state.phase == phaseOpen {
		t.send(quit{ID: t.newID()})
	}
	for _, s := range t.state.sources {
		t.closeRun(s, runEnded{})
	}
	t.failPendingCommands(pipelineClosed())
	t.goIdle(socketUsable, callerClosed{})
	t.state.phase = phaseClosed
}

func (t *transition) goIdle(socket socketCondition, reason idleReason) {
	t.cancelTimers()
	t.emit(goIdleOutput{socket, reason})
	t.state.phase = phaseIdle
	t.state.sources = nil
	t.state.pending = nil
	t.state.waiting = waitingList{}
	t.state.uploads = t.state.uploads.cleared()
}
