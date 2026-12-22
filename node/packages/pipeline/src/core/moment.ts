export interface Time {
  /** The wall clock in epoch milliseconds. Only the expiry of a token is measured with it. */
  readonly now: number
  /** A monotonic reading in milliseconds, so a jump of the wall clock cannot end a window early. */
  readonly elapsed: number
}

export interface Moment extends Time {
  /** A random value from 0 to 1. */
  readonly random: number
}
