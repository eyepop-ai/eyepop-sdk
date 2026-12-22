const DELTA_SECONDS = /^[ \t]*(\d+)[ \t]*$/
const IMF_FIXDATE = /^[ \t]*([A-Z][a-z]{2}, \d{2} [A-Z][a-z]{2} \d{4} \d{2}:\d{2}:\d{2} GMT)[ \t]*$/

/** The delay in milliseconds a Retry-After header asks for, or undefined for no hint. The backoff caps it. */
export function parseRetryAfter(value: string | null, now: number): number | undefined {
  if (value === null) return undefined
  const seconds = DELTA_SECONDS.exec(value)?.[1]
  if (seconds !== undefined) return Math.min(Number(seconds) * 1_000, Number.MAX_SAFE_INTEGER)
  const text = IMF_FIXDATE.exec(value)?.[1]
  if (text === undefined) return undefined
  const date = new Date(text)
  // The parser takes a wrong weekday and a day past the end of its month, so only a date that writes back the same is one.
  return date.toUTCString() === text ? Math.max(date.getTime() - now, 0) : undefined
}
