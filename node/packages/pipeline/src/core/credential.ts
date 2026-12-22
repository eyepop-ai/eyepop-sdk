import type { Time } from './moment'
import type { Settings } from './settings'

/** When the token runs out. The token itself stays in the shell. */
export type Credential =
  | { readonly kind: 'none' }
  | { readonly kind: 'held'; readonly expiresAt: number }
  /** A failure demanded a new token, so every connect exchanges until one arrives. */
  | { readonly kind: 'exchangeOwed' }

/** What a connect authorizes with: the token the shell holds, or a new one it exchanges the key for first. */
export type ConnectToken = 'held' | 'exchanged'

export function tokenFor(credential: Credential, { now }: Time, { tokenMargin }: Settings): ConnectToken {
  return credential.kind === 'held' && credential.expiresAt - now >= tokenMargin ? 'held' : 'exchanged'
}
