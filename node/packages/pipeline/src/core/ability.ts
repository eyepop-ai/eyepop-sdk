import type { SdkError } from './sdkError'

/** The name in the field it is sent in, unchanged. The server keeps an alias and a UUID apart. */
export type WireName = { readonly ability: string } | { readonly abilityUuid: string }

export type AbilityNameResult =
  { readonly kind: 'named'; readonly name: WireName } | { readonly kind: 'refused'; readonly error: SdkError }

const UUID = /^([0-9a-f]{32}|[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12})$/i

/** Reads the one name a caller gives an ability: an alias with its tag, or a UUID. */
export function abilityName(name: string): AbilityNameResult {
  if (name.includes(':')) return { kind: 'named', name: { ability: name } }
  if (UUID.test(name)) return { kind: 'named', name: { abilityUuid: name } }
  const message = 'an ability that is not a UUID needs a tag: add one, such as eyepop.person:latest'
  return { kind: 'refused', error: { kind: 'invalid_config', message } }
}
