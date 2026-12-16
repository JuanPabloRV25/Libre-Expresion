import type { Advisor, Band } from './commissions'

type Rates = readonly [number, number, number, number]
const standard: readonly [Rates, Rates] = [[3, 3, 2, 1], [2, 2, 1.5, 1]]
const rollos: readonly [Rates, Rates] = [[4, 4, 3, 1], [3, 3, 2, 1]]
const empaque: readonly [Rates, Rates] = [[5, 5, 4, 1], [4, 4, 3, 1]]

function bands(lines: readonly string[], amounts: readonly [Rates, Rates]): Band[] {
  return lines.flatMap(line => [false, true].flatMap(credit => amounts.map(([onTime, early, late, final], index) =>
    ({ line, credit, minimum: index === 0 ? 75 : 50, onTime, early, late, final }))))
}

const shared = () => [...bands(['Rollos'], rollos), ...bands(['Empaque', 'Publicomercial', 'Digital'], empaque)]

export const commissionPresets: Advisor[] = [
  { name: 'Asesor Demo Uno', aliases: ['Plantilla de Ejemplo Uno', 'Uno Plantilla de Ejemplo'], target: 0, chief: false,
    bands: bands(['Empaque', 'Rollos', 'Publicomercial', 'Gran Formato'], standard) },
  { name: 'Asesor Demo Dos', aliases: ['Plantilla de Ejemplo Dos', 'Dos Plantilla de Ejemplo'], target: 0, chief: false, bands: shared() },
  { name: 'Asesor Demo Tres', aliases: ['Plantilla de Ejemplo Tres', 'Tres Plantilla de Ejemplo'], target: 0, chief: false, bands: shared() },
  { name: 'Asesor Demo Cuatro', aliases: ['Plantilla de Ejemplo Cuatro'], target: 0, chief: false,
    bands: [...bands(['Empaque'], empaque), ...bands(['Rollos', 'Publicomercial', 'Digital'], standard)] },
]

export function sourceAdvisorKey(name: string) {
  return name.normalize('NFD').replace(/\p{M}/gu, '').trim().toUpperCase().replace(/\s+/g, ' ')
}

export function advisorKey(name: string) {
  return sourceAdvisorKey(name).split(' ').sort().join(' ')
}

export function displayAdvisor(name: string) {
  const key = advisorKey(name)
  return commissionPresets.find(preset => [preset.name, ...preset.aliases].some(alias => advisorKey(alias) === key))?.name ?? name
}
