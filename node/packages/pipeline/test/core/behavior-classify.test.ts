import { classify, type Facts, type Verdict } from '../../src/core/supervision'
import {
  causeOf,
  failureOf,
  loadFixture,
  replay,
  type FixtureCase,
  type FixtureCause,
  type FixtureFailure,
} from './fixtures'

interface ClassifyCase extends FixtureCase {
  readonly failure: FixtureFailure
  readonly facts?: Partial<Facts>
  readonly verdict: {
    readonly kind: string
    readonly cause?: FixtureCause
    readonly floorMs?: number
    readonly immediate?: boolean
    readonly forceExchange?: boolean
    readonly upgradeRetry?: boolean
  }
}

const cases: readonly ClassifyCase[] = loadFixture('classify.json')

replay(cases, ({ failure, facts, verdict }) => {
  const got = describeVerdict(
    classify(failureOf(failure), { popPending: false, upgradeRetried: false, hasWork: false, ...facts }),
  )
  const want = JSON.stringify({
    kind: verdict.kind,
    cause: verdict.cause && causeOf(verdict.cause),
    floorMs: verdict.floorMs,
    immediate: verdict.immediate ?? false,
    forceExchange: verdict.forceExchange ?? false,
    upgradeRetry: verdict.upgradeRetry ?? false,
  })
  return got === want ? '' : `verdict is ${got}, want ${want}`
})

function describeVerdict(verdict: Verdict): string {
  const hasNewToken = verdict.kind === 'retryWithNewToken'
  return JSON.stringify({
    kind: hasNewToken ? 'retry' : verdict.kind,
    cause: verdict.kind === 'idle' ? undefined : causeOf(verdict.cause),
    floorMs: verdict.kind === 'retry' ? verdict.floor : undefined,
    immediate: hasNewToken,
    forceExchange: hasNewToken,
    upgradeRetry: hasNewToken && verdict.after === 'upgradeRefusal',
  })
}
