export interface Waiter {
  readonly id: string
  readonly since: number
  /** One the server held before goes ahead of the ones that waited before it came back, until the next connect. */
  readonly arrival: 'joined' | 'returned'
}

/** The sources the server had no room for, in the order they are sent again. */
export interface WaitingList {
  readonly waiters: readonly Waiter[]
  /** The head, sent and not yet answered. */
  readonly probe?: string
  /** Refusals since the head was last accepted. */
  readonly attempt: number
}

export const emptyWaitingList: WaitingList = { waiters: [], attempt: 0 }

export function isWaiting({ waiters }: WaitingList, id: string): boolean {
  return waiters.some((waiter) => waiter.id === id)
}

/** Whether it waits and is not on the wire. Only the probe is. */
export function isHeldBack(list: WaitingList, id: string): boolean {
  return isWaiting(list, id) && list.probe !== id
}

export function insertWaiter(list: WaitingList, index: number, waiter: Waiter): WaitingList {
  return { ...list, waiters: list.waiters.toSpliced(index, 0, waiter) }
}

export function withoutWaiter({ waiters, probe, attempt }: WaitingList, id: string): WaitingList {
  return {
    waiters: waiters.filter((waiter) => waiter.id !== id),
    probe: probe === id ? undefined : probe,
    attempt,
  }
}

/** The server took the head: that is progress, so every other waiter's clock starts again. */
export function headAccepted(list: WaitingList, id: string, now: number): WaitingList {
  return {
    waiters: list.waiters.filter((waiter) => waiter.id !== id).map((waiter) => ({ ...waiter, since: now })),
    attempt: 0,
  }
}

export function reopened({ waiters }: WaitingList): WaitingList {
  return { waiters: waiters.map((waiter) => ({ ...waiter, arrival: 'joined' })), attempt: 0 }
}
