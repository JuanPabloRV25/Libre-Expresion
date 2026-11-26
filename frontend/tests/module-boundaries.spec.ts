import { readFileSync, readdirSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { expect, it } from 'vitest'

const features = fileURLToPath(new URL('../src/features/', import.meta.url))
const backend = fileURLToPath(new URL('../../backend/', import.meta.url))
const projects = ['Portal.Api', 'Portal.Application', 'Portal.Domain', 'Portal.Infrastructure']
const modulePairs = [['commercial', 'financial'], ['financial', 'commercial']] as const
const backendPairs = [['Commercial', 'Financial'], ['Financial', 'Commercial']] as const

function filesUnder(directory: string, extensions: RegExp): string[] {
  return readdirSync(directory, { withFileTypes: true }).flatMap(entry => {
    const path = join(directory, entry.name)
    if (entry.isDirectory()) return filesUnder(path, extensions)
    return entry.isFile() && extensions.test(entry.name) ? [path] : []
  })
}

it('keeps Commercial and Financial features independent in Vue and CSS', () => {
  const violations = modulePairs.flatMap(([module, other]) => {
    const otherModule = new RegExp(`(?:^|/)${other}(?:/|$)`)
    return filesUnder(join(features, module), /\.(?:vue|tsx?|mjs|js|css)$/).flatMap(file => {
      const source = readFileSync(file, 'utf8')
      const imports = source.matchAll(/(?:\bfrom\s*|\bimport\s*(?:\(\s*)?|@import\s+url\(\s*)['"]([^'"]+)['"]/g)
      return [...imports].filter(([, target]) => otherModule.test(target)).map(([, target]) => `${file} imports ${target}`)
    })
  })

  expect(violations).toEqual([])
})

it('keeps Commercial and Financial namespaces independent in the backend', () => {
  const violations = projects.flatMap(project => backendPairs.flatMap(([module, other]) => {
    const otherNamespace = new RegExp(`\\bPortal\\.(?:Api|Application|Domain|Infrastructure)\\.${other}\\b`)
    return filesUnder(join(backend, project, module), /\.cs$/).filter(file => otherNamespace.test(readFileSync(file, 'utf8')))
  }))

  expect(violations).toEqual([])
})
