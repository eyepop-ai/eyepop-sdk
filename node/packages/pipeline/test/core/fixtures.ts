import { readdirSync, readFileSync } from 'node:fs'
import { expect, test } from 'vitest'
import type { SdkError } from '../../src/core/sdkError'
import type { Failure } from '../../src/core/supervision'

export interface FixtureCase {
  readonly name: string
  readonly diverges?: Readonly<Record<string, string>>
}

export interface FixtureCause {
  readonly kind: string
  readonly status?: number
  readonly closeCode?: number
  readonly errorCode?: string
}

export interface FixtureFailure {
  readonly kind: Failure['kind']
  readonly status?: number
  readonly code?: number
  readonly reason?: string
  readonly retryAfterMs?: number
}

const examples = new URL('../../../../../protocol/examples/', import.meta.url)

export function readExample(path: string): string {
  return readFileSync(new URL(path, examples), 'utf8')
}

export function exampleFiles(folder: string, prefix: string): string[] {
  const files = readdirSync(new URL(folder, examples)).filter((file) => file.startsWith(prefix))
  expect(files).not.toHaveLength(0)
  return files.map((file) => folder + file)
}

export function loadFixture<T extends FixtureCase>(file: string): readonly T[] {
  const cases: readonly T[] = JSON.parse(readExample(file))
  expect(cases).not.toHaveLength(0)
  return cases
}

/** One test per case. The problem is empty when the case holds; a case marked as a Node divergence must not hold. */
export function replay<T extends FixtureCase>(cases: readonly T[], problemOf: (fixtureCase: T) => string): void {
  for (const fixtureCase of cases) {
    test(fixtureCase.name, () => {
      const problem = problemOf(fixtureCase)
      const reason = fixtureCase.diverges?.node
      if (reason === undefined) expect(problem).toBe('')
      else expect(problem, `passes but is marked as a known Node divergence (${reason})`).not.toBe('')
    })
  }
}

export function failureOf({ kind, status, code, reason, retryAfterMs: retryAfter }: FixtureFailure): Failure {
  switch (kind) {
    case 'exchange':
    case 'upgrade':
      return { kind, status, retryAfter }
    case 'closed':
      return { kind, code, reason }
    case 'unexpected':
    case 'silent':
      return { kind }
  }
}

/** The message text is not part of the contract. */
export function causeOf({ kind, status, closeCode, errorCode }: FixtureCause | SdkError): string {
  return JSON.stringify([kind, status ?? null, closeCode ?? null, errorCode ?? null])
}
