#!/usr/bin/env node
// Prints "dir name version" per workspace. Order is directory order: with one
// workspace nothing needs a dependency sort or pinned ranges, so add them when a second one depends on the first.
import { readdirSync, readFileSync } from 'node:fs'

for (const d of readdirSync('packages', { withFileTypes: true })) {
  if (!d.isDirectory()) continue
  const dir = `packages/${d.name}`
  const { name, version } = JSON.parse(readFileSync(`${dir}/package.json`, 'utf8'))
  console.log(dir, name, version)
}
