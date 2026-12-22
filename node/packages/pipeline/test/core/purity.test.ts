import { readdirSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import ts from 'typescript'
import { expect, test } from 'vitest'

const core = fileURLToPath(new URL('../../src/core/', import.meta.url))
const GLOBALS_FILE = `${core}pure-globals.d.ts`
const PROBE_FILE = `${core}probe.ts`

// Compiled against the language alone, the core cannot name a timer, a socket, the process, a file or the console.
// These are the only host names it may use, and each is a pure function of its input.
const pureGlobals = `
  declare class URL {
    constructor(text: string)
    static canParse(text: string): boolean
    readonly href: string
    readonly protocol: string
    readonly hostname: string
    readonly username: string
    readonly password: string
  }
  declare class TextEncoder {
    encode(text: string): Uint8Array
  }
`

const options: ts.CompilerOptions = {
  target: ts.ScriptTarget.ES2024,
  module: ts.ModuleKind.ESNext,
  moduleResolution: ts.ModuleResolutionKind.Bundler,
  lib: ['lib.es2024.d.ts'],
  types: [],
  strict: true,
  noEmit: true,
}

/** What makes the files impure: a name the language does not have, or its own clock or random source. */
function impurities(files: readonly string[], probe = ''): readonly string[] {
  const virtual = new Map([
    [GLOBALS_FILE, pureGlobals],
    [PROBE_FILE, probe],
  ])
  const host = ts.createCompilerHost(options)
  const { getSourceFile, fileExists } = host
  host.fileExists = (name) => virtual.has(name) || fileExists(name)
  host.getSourceFile = (name, target) => {
    const text = virtual.get(name)
    return text === undefined ? getSourceFile(name, target) : ts.createSourceFile(name, text, target, true)
  }
  const program = ts.createProgram([...files, ...virtual.keys()], options, host)
  const unknownNames = ts
    .getPreEmitDiagnostics(program)
    .map(({ messageText }) => ts.flattenDiagnosticMessageText(messageText, ' '))
  const clocks = program
    .getSourceFiles()
    .filter(({ fileName, isDeclarationFile }) => !isDeclarationFile && fileName.startsWith(core))
    .flatMap((file) => clockReads(file, file))
  return [...unknownNames, ...clocks]
}

function clockReads(node: ts.Node, file: ts.SourceFile): readonly string[] {
  const text = node.getText(file)
  const isClock =
    (ts.isPropertyAccessExpression(node) && ['Date.now', 'Math.random'].includes(text)) ||
    (ts.isNewExpression(node) && node.expression.getText(file) === 'Date' && !node.arguments?.length) ||
    (ts.isCallExpression(node) && node.expression.getText(file) === 'Date')
  const inside: string[] = []
  ts.forEachChild(node, (child) => {
    inside.push(...clockReads(child, file))
  })
  return isClock ? [text, ...inside] : inside
}

test('the core does no I/O and reads no clock, environment or random source', () => {
  const files = readdirSync(core).map((file) => core + file)
  expect(files).not.toHaveLength(0)

  expect(impurities(files)).toEqual([])
})

test.each([
  'Date.now()',
  'new Date()',
  'Date()',
  'Math.random()',
  'process.env',
  'setTimeout(() => {}, 1)',
  'console.log()',
  'fetch("https://example.com")',
  'performance.now()',
  'Buffer.from("")',
  'import("node:fs")',
])('the scan finds %s', (impure) => {
  expect(impurities([], `export const probe = ${impure}`)).not.toEqual([])
})
