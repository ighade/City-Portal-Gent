import { api } from '@/lib/api'
import { fmtTime } from '@/lib/format'
import type { EzParkOption, EzParkVariant, Linkup, LinkupMode, LinkupParticipant, LinkupRouteSegment } from '@/lib/types'

export const MODE_LABEL: Record<LinkupMode, string> = { foot: 'Te voet', bike: 'Fiets', car: 'Auto', transit: 'OV' }
export const MODES = Object.keys(MODE_LABEL) as LinkupMode[]
export const PALETTE = ['#2563eb', '#dc2626', '#16a34a', '#9333ea', '#ea580c', '#0891b2', '#be185d', '#65a30d']

/** Binnen deze afstand van de plek telt iemand als aangekomen. */
export const ARRIVED_METERS = 100

const API_MODE = { foot: 'foot-walking', bike: 'cycling-regular', car: 'car' } as const

export const time = (value: string | number | Date) => fmtTime(new Date(value))

/** "over 12 min" / "over 1 u 5 min" / "nu". */
export function inMinutes(at: number, now: number): string {
  const m = Math.round((at - now) / 60_000)
  if (m <= 0) return 'nu'
  if (m < 60) return `over ${m} min`
  return `over ${Math.floor(m / 60)} u${m % 60 ? ` ${m % 60} min` : ''}`
}

export interface Summary {
  coming: number
  arrived: number
  /** Komt wel, maar heeft nog geen route of aankomst gekozen. */
  unknown: number
  pending: number
  /** Wanneer de laatste deelnemer met een bekende aankomst er is. */
  lastEta: number | null
  everyoneThere: boolean
}

export function summarize(participants: LinkupParticipant[]): Summary {
  const coming = participants.filter((p) => p.status === 'accepted')
  const open = coming.filter((p) => !p.arrivedAtUtc)
  const etas = open.filter((p) => p.etaAtUtc).map((p) => new Date(p.etaAtUtc!).getTime())
  return {
    coming: coming.length,
    arrived: coming.length - open.length,
    unknown: open.length - etas.length,
    pending: participants.filter((p) => p.status === 'pending').length,
    lastEta: etas.length ? Math.max(...etas) : null,
    everyoneThere: coming.length > 0 && open.length === 0,
  }
}

export function headline(s: Summary, now: number): string {
  if (s.everyoneThere) return 'Iedereen is er 🎉'
  if (s.lastEta === null) return s.coming > 0 ? 'Nog niemand heeft een aankomst gekozen' : 'Nog niemand heeft toegezegd'
  const hint = s.unknown + s.pending > 0 ? ' (van wie al een aankomst weet)' : ''
  return `Iedereen is er rond ${time(s.lastEta)} · ${inMinutes(s.lastEta, now)}${hint}`
}

export function rank(p: LinkupParticipant): [number, number] {
  if (p.arrivedAtUtc) return [0, new Date(p.arrivedAtUtc).getTime()]
  if (p.status === 'accepted') return p.etaAtUtc ? [1, new Date(p.etaAtUtc).getTime()] : [2, 0]
  if (p.status === 'pending') return [3, 0]
  return [4, 0]
}

export interface Plan {
  mode: LinkupMode
  start: { lat: number; lon: number }
  durationMinutes: number
  arriveAt: Date
  segments: LinkupRouteSegment[]
  parkingName: string | null
  avoidLez: boolean
  options: EzParkOption[]
}

export const bestVariant = (o: EzParkOption): EzParkVariant =>
  o.variants.reduce((a, b) => (Date.parse(b.arrivalAt) < Date.parse(a.arrivalAt) ? b : a))

/** De route-API geeft [lon, lat]; een stuk route bewaart [lat, lon]. */
const toLatLon = (coords: number[][]) => coords.map(([lon, lat]) => [lat!, lon!])

const legSegment = (l: {
  mode: string; color?: string; coordinates: number[][]; line?: string; from: string; to: string
  departureAt: string; arrivalAt: string; distanceKm: number
}): LinkupRouteSegment => ({
  kind: l.mode, color: l.color ?? null, points: l.coordinates, line: l.line ?? null, from: l.from, to: l.to,
  departureAt: l.departureAt, arrivalAt: l.arrivalAt, distanceKm: l.distanceKm,
})

/** Rekent één route uit voor een vertrek nu; de aankomst volgt daaruit of uit het OV-/EZ Park-antwoord. */
export async function planRoute(
  linkup: Linkup, mode: LinkupMode, start: { lat: number; lon: number }, avoidLez: boolean, ez: boolean, slug: string | null,
): Promise<Plan> {
  const points = { startLat: start.lat, startLon: start.lon, endLat: linkup.lat, endLon: linkup.lon }
  const departAt = Date.now()
  const base = { mode, start, avoidLez: mode === 'car' && avoidLez }

  if (mode === 'transit') {
    const r = await api.transit.route({ ...points, departInMinutes: 0 })
    const arriveAt = new Date(r.arrivalAt)
    return { ...base, durationMinutes: (arriveAt.getTime() - departAt) / 60_000, arriveAt, parkingName: null, options: [], segments: r.legs.map(legSegment) }
  }
  if (mode === 'car' && ez) {
    const r = await api.ezPark({ ...points, departInMinutes: 0, avoidLez })
    if (r.options.length === 0) throw new Error(r.warning ?? 'Geen EZ Park-parking gevonden voor deze rit.')
    const option = r.options.find((o) => o.slug === slug)
      ?? r.options.reduce((a, b) => (Date.parse(bestVariant(b).arrivalAt) < Date.parse(bestVariant(a).arrivalAt) ? b : a))
    const variant = bestVariant(option)
    const arriveAt = new Date(variant.arrivalAt)
    return {
      ...base, durationMinutes: (arriveAt.getTime() - departAt) / 60_000, arriveAt, parkingName: option.name, options: r.options,
      segments: variant.legs.filter((l) => l.coordinates.length > 1).map(legSegment),
    }
  }
  const route = await api.routePlan({ ...points, mode: API_MODE[mode], checkLez: mode === 'car' && avoidLez })
  const arriveAt = new Date(departAt + route.durationMinutes * 60_000)
  return {
    ...base, durationMinutes: route.durationMinutes, arriveAt, parkingName: null, options: [],
    segments: [{
      kind: mode === 'car' ? 'drive' : mode === 'bike' ? 'bike' : 'walk', color: null, points: toLatLon(route.coordinates),
      from: 'Start', to: linkup.placeName, departureAt: new Date(departAt).toISOString(),
      arrivalAt: arriveAt.toISOString(), distanceKm: route.distanceKm,
    }],
  }
}
