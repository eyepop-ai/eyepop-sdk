#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

want=$(../scripts/version.sh "${TAG:?set TAG, e.g. v5.0.0}" npm)
name=$(node -p "require('./packages/pipeline/package.json').name")

scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT
cd "$scratch"
npm init -y >/dev/null

# npm took about two minutes to serve 5.0.1 after accepting it.
start=$SECONDS
until npm install --no-audit --no-fund --prefer-online "$name@$want" >/dev/null 2>&1; do
  ((SECONDS - start < 300)) || { echo "cannot install $name@$want after 300s" >&2; exit 1; }
  echo "waiting for npm to serve $name@$want ($((SECONDS - start))s)"
  sleep 15
done

node --input-type=module - "$name" "$want" <<'JS'
const [name, want] = process.argv.slice(2)
const esm = (await import(name)).eyepop.version()
if (esm !== want) {
  console.error(`${name}: got ${esm}, want ${want}`)
  process.exit(1)
}
console.log(`ok ${name}@${want}`)
JS
