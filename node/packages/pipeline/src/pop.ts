import type { Pop } from './protocol.generated.ts'

export function popFrom(pop: string | Pop): Pop {
  return typeof pop === 'string' ? { components: [{ type: 'inference', ability: withTag(pop) }] } : pop
}

function withTag(ability: string): string {
  return ability.includes(':') ? ability : `${ability}:latest`
}
