import { inspect } from 'node:util'
import { expect, test } from 'vitest'
import {
  ApiKey,
  configFromEnvironment,
  type ConfigArgs,
  type ConfigResult,
  type ResolvedConfig,
} from '../../src/core/config'
import { settingsFor } from '../../src/core/settings'
import { loadFixture, replay, type FixtureCase } from './fixtures'

interface ConfigCase extends FixtureCase {
  readonly env: Readonly<Record<string, string>>
  readonly args?: Omit<ConfigArgs, 'giveUpAfterMs'> & { readonly giveUpMs?: number }
  readonly config?: {
    readonly pipelineUrl: string
    readonly auth: { readonly kind: string; readonly authUrl?: string; readonly apiKey?: string }
    readonly accountUuid?: string
    readonly giveUpMs: number
  }
  readonly error?: { readonly kind: string; readonly messageLacks: readonly string[] }
}

const cases: readonly ConfigCase[] = loadFixture('config.json')

replay(cases, ({ env, args, config, error }) => {
  const { giveUpMs, ...texts } = args ?? {}
  const result = configFromEnvironment(env, { ...texts, giveUpAfterMs: giveUpMs })
  if (result.kind === 'refused') {
    if (error === undefined) return `refused with "${result.error.message}", want a config`
    if (result.error.kind !== error.kind) return `refused with ${result.error.kind}, want ${error.kind}`
    const echoed = error.messageLacks.find((secret) => result.error.message.includes(secret))
    return echoed === undefined ? '' : `the message echoes "${echoed}"`
  }
  if (config === undefined) return 'built a config, want it refused'
  const { auth, ...rest } = config
  const got = describeConfig(result.config)
  const want = JSON.stringify([rest.pipelineUrl, auth.kind, auth.authUrl, auth.apiKey, rest.accountUuid, rest.giveUpMs])
  return got === want ? '' : `built ${got}, want ${want}`
})

function describeConfig({ pipelineUrl, auth, accountUuid, giveUpAfterMs }: ResolvedConfig): string {
  const [authUrl, apiKey] =
    auth.kind === 'exchange' ? [withoutSlash(auth.authUrl), auth.apiKey.reveal()] : [undefined, undefined]
  return JSON.stringify([withoutSlash(pipelineUrl), auth.kind, authUrl, apiKey, accountUuid, giveUpAfterMs])
}

// A URL library may or may not write the "/" of an empty path.
function withoutSlash(url: string): string {
  return url.replace(/\/$/, '')
}

function withPipelineUrl(pipelineUrl: string): ConfigResult {
  return configFromEnvironment({ EYEPOP_ENV: 'local' }, { pipelineUrl })
}

test.each(['http://127.4.5.6', 'http://[::1]:9002', 'HTTP://LOCALHOST:9002'])(
  'plain http to the loopback host of %s is accepted',
  (url) => {
    expect(withPipelineUrl(url).kind).toBe('resolved')
  },
)

test.each([
  'ftp://pipeline.example.com',
  'http://127.0.0.1.example.com',
  'https:pipeline.example.com',
  'https:///pipeline.example.com',
  'https://pipeline.exam\nple.com',
  'https://user@pipeline.example.com',
])('a pipeline URL the parser would mend or that is not safe is refused: %j', (url) => {
  expect(withPipelineUrl(url).kind).toBe('refused')
})

test('a missing API key says which variable to set', () => {
  expect(configFromEnvironment({})).toMatchObject({ error: { message: expect.stringContaining('EYEPOP_API_KEY') } })
})

const configWithKey = configFromEnvironment({ EYEPOP_API_KEY: 'secret-key' })

test.each([
  ['inspected', inspect(configWithKey, { depth: null, showHidden: true })],
  ['serialized', JSON.stringify(configWithKey)],
  ['printed', String(new ApiKey('secret-key'))],
])('an API key is not shown when it is %s', (_how, shown) => {
  expect(shown).not.toContain('secret-key')
})

test('the give-up limit of a config is both the give-up limit and the wait bound', () => {
  const result = configFromEnvironment({ EYEPOP_ENV: 'local' }, { giveUpAfterMs: 1_800_000 })

  expect(result.kind === 'resolved' && settingsFor(result.config)).toMatchObject({
    giveUpDuration: 1_800_000,
    waitBound: 1_800_000,
  })
})

test('a give-up limit that is not a number is refused', () => {
  expect(configFromEnvironment({ EYEPOP_ENV: 'local' }, { giveUpAfterMs: Number.NaN }).kind).toBe('refused')
})
