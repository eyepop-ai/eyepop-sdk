#!/usr/bin/env node
// Prints "dir name version" per workspace. With one workspace nothing needs a dependency sort or pinned
// ranges, so a second workspace fails here until publish order and stamped ranges come back.
import { readdirSync, readFileSync } from 'node:fs'

const dirs = readdirSync('packages', { withFileTypes: true }).filter((d) => d.isDirectory())
if (dirs.length !== 1) {
  console.error(
    `expected one workspace in packages/, found ${dirs.length}: restore dependency order and range stamping`,
  )
  process.exit(1)
}
for (const d of dirs) {
  const dir = `packages/${d.name}`
  const { name, version } = JSON.parse(readFileSync(`${dir}/package.json`, 'utf8'))
  console.log(dir, name, version)
}
