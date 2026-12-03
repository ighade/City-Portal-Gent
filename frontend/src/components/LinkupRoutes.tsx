import { useEffect, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { api, ApiError } from '../api'
import L, { addThemedBasemap, GENT_CENTER } from '../leaflet'
import { TransitLegsOverview } from './TransitLegsOverview'
import type { OverviewLeg } from './TransitLegsOverview'
import type { EzParkOption, EzParkVariant, FriendMe, Linkup, LinkupMode, LinkupRouteSegment, LinkupParticipant } from '../types'

const MODE_LABEL: Record<LinkupMode, string> = { foot: 'Te voet', bike: 'Fiets', car: 'Auto', transit: 'OV' }
const MODES = Object.keys(MODE_LABEL) as LinkupMode[]
const API_MODE = { foot: 'foot-walking', bike: 'cycling-regular', car: 'car' } as const
const PALETTE = ['#2563eb', '#dc2626', '#16a34a', '#9333ea', '#ea580c', '#0891b2', '#be185d', '#65a30d']

const timeFmt = new Intl.DateTimeFormat('nl-BE', { timeZone: 'Europe/Brussels', hour: '2-digit', minute: '2-digit' })
const dayFmt = new Intl.DateTimeFormat('nl-BE', { timeZone: 'Europe/Brussels', weekday: 'short', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })
const sameDay = new Intl.DateTimeFormat('nl-BE', { timeZone: 'Europe/Brussels', dateStyle: 'short' })
/** Alleen het uur als het vandaag is, anders met de dag erbij. */
const fmt = (value: Date | string) => {
  const d = typeof value === 'string' ? new Date(value) : value
  return sameDay.format(d) === sameDay.format(new Date()) ? timeFmt.format(d) : dayFmt.format(d)
}

interface Plan {
  mode: LinkupMode
  start: { lat: number; lon: number }
  durationMinutes: number
  arriveAt: Date
  segments: LinkupRouteSegment[]
  parkingName: string | null
  avoidLez: boolean
  options: EzParkOption[]
}

interface Evaluated {
  durationMinutes: number
  arriveAt: Date
  segments: LinkupRouteSegment[]
  parkingName: string | null
  options: EzParkOption[]
}

const toLatLon = (coords: number[][]) => coords.map(([lon, lat]) => [lat, lon])
const bestVariant = (o: EzParkOption): EzParkVariant => o.variants.reduce((a, b) => (Date.parse(b.arrivalAt) < Date.parse(a.arrivalAt) ? b : a))

function currentPosition(): Promise<{ lat: number; lon: number }> {
  return new Promise((resolve, reject) => {
    if (!navigator.geolocation) return reject(new Error('Locatie wordt niet ondersteund door deze browser.'))
    navigator.geolocation.getCurrentPosition(
      (p) => resolve({ lat: p.coords.latitude, lon: p.coords.longitude }),
      () => reject(new Error('Je locatie is niet beschikbaar. Klik op de kaart om je startpunt te kiezen.')),
      { enableHighAccuracy: false, timeout: 8000 },
    )
  })
}

/** Rekent één route uit voor een vertrek nu; de aankomst volgt daaruit of uit het OV-/EZ Park-antwoord. */
async function planRoute(
  linkup: Linkup, mode: LinkupMode, start: { lat: number; lon: number }, avoidLez: boolean, ez: boolean, slug: string | null,
): Promise<Plan> {
  const to = { lat: linkup.lat, lon: linkup.lon, name: linkup.placeName }
  const e = await evaluate(mode, start, to, avoidLez, ez, slug)
  return { mode, start, avoidLez: mode === 'car' && avoidLez, ...e }
}

async function evaluate(
  mode: LinkupMode, start: { lat: number; lon: number }, to: { lat: number; lon: number; name?: string },
  avoidLez: boolean, ez: boolean, slug: string | null,
): Promise<Evaluated> {
  const points = { startLat: start.lat, startLon: start.lon, endLat: to.lat, endLon: to.lon }
  const departAt = Date.now()
  const departIn = 0

  if (mode === 'transit') {
    const r = await api.transit.route({ ...points, departInMinutes: departIn })
    const arriveAt = new Date(r.arrivalAt)
    return {
      durationMinutes: (arriveAt.getTime() - departAt) / 60_000, arriveAt, parkingName: null, options: [],
      segments: r.legs.map((l) => ({ kind: l.mode, color: l.color ?? null, points: l.coordinates, line: l.line ?? null, from: l.from, to: l.to, departureAt: l.departureAt, arrivalAt: l.arrivalAt, distanceKm: l.distanceKm })),
    }
  }
  if (mode === 'car' && ez) {
    const r = await api.ezPark({ ...points, departInMinutes: departIn, avoidLez })
    if (r.options.length === 0) throw new Error(r.warning ?? 'Geen EZ Park-parking gevonden voor deze rit.')
    const option = r.options.find((o) => o.slug === slug) ?? r.options.reduce((a, b) => (Date.parse(bestVariant(b).arrivalAt) < Date.parse(bestVariant(a).arrivalAt) ? b : a))
    const variant = bestVariant(option)
    const arriveAt = new Date(variant.arrivalAt)
    return {
      durationMinutes: (arriveAt.getTime() - departAt) / 60_000, arriveAt, parkingName: option.name, options: r.options,
      segments: variant.legs.filter((l) => l.coordinates.length > 1).map((l) => ({ kind: l.mode, color: l.color ?? null, points: l.coordinates, line: l.line ?? null, from: l.from, to: l.to, departureAt: l.departureAt, arrivalAt: l.arrivalAt, distanceKm: l.distanceKm })),
    }
  }
  const route = await api.routePlan({ ...points, mode: API_MODE[mode], checkLez: mode === 'car' && avoidLez })
  return {
    durationMinutes: route.durationMinutes, arriveAt: new Date(departAt + route.durationMinutes * 60_000), parkingName: null, options: [],
    segments: [{
      kind: mode === 'car' ? 'drive' : mode === 'bike' ? 'bike' : 'walk', color: null, points: toLatLon(route.coordinates),
      from: 'Start', to: to.name ?? 'Bestemming', departureAt: new Date(departAt).toISOString(),
      arrivalAt: new Date(departAt + route.durationMinutes * 60_000).toISOString(), distanceKm: route.distanceKm,
    }],
  }
}

const KIND_TO_LEG: Record<string, OverviewLeg['mode']> = { walk: 'walk', bike: 'bike', drive: 'car', bus: 'bus', tram: 'tram' }

/** Zet bewaarde stukken om naar het tijdlijnoverzicht van de routeplanner; leeg als de tijden ontbreken (oudere routes). */
function toLegs(segments: LinkupRouteSegment[]): OverviewLeg[] {
  const legs: OverviewLeg[] = []
  for (const seg of segments) {
    const mode = KIND_TO_LEG[seg.kind]
    if (!mode) continue
    if (!seg.departureAt || !seg.arrivalAt) return []
    legs.push({
      mode, line: seg.line ?? undefined, from: seg.from ?? '', to: seg.to ?? '', fromLat: 0, fromLon: 0, toLat: 0, toLon: 0,
      departureAt: seg.departureAt, arrivalAt: seg.arrivalAt, distanceKm: seg.distanceKm ?? 0, delayMinutes: 0,
      coordinates: [], color: seg.color ?? undefined,
    })
  }
  return legs
}

function Summary({ label, children }: { label: string; children: ReactNode }) {
  return <div className="row" style={{ justifyContent: 'space-between' }}><span className="muted">{label}</span><strong>{children}</strong></div>
}

/** Het routeoverzicht zoals in de routeplanner: tijdlijn met stukken, plus de feiten eronder. */
function RouteOverview({ segments, startLabel, endLabel, vervoer, parkingName, avoidLez, arriveAt, departAt }: {
  segments: LinkupRouteSegment[]; startLabel: string; endLabel: string; vervoer: string; parkingName?: string | null; avoidLez?: boolean
  arriveAt: Date | null; departAt: Date | null
}) {
  const legs = toLegs(segments)
  const km = segments.reduce((sum, s) => sum + (s.distanceKm ?? 0), 0)
  return (
    <div className="linkup-overview">
      {legs.length > 0 && <TransitLegsOverview legs={legs} startLabel={startLabel} endLabel={endLabel} />}
      <div style={{ display: 'grid', gap: 8, marginTop: 12 }}>
        <Summary label="Vervoer">{vervoer}</Summary>
        {departAt && <Summary label="Vertrek">{fmt(departAt)}</Summary>}
        {arriveAt && <Summary label="Aankomst">{fmt(arriveAt)}</Summary>}
        {km > 0 && <Summary label="Afstand">{km.toFixed(1)} km</Summary>}
        {parkingName && <Summary label="Parkeren (EZ Park)">{parkingName}</Summary>}
        {avoidLez && <Summary label="LEZ">gecontroleerd</Summary>}
      </div>
      {legs.length === 0 && <p className="note">Geen gedetailleerd overzicht bewaard; kies je route opnieuw.</p>}
    </div>
  )
}

function participantRoute(p: LinkupParticipant): LinkupRouteSegment[] {
  return p.arrivedAtUtc ? [] : p.route ?? []
}

/** Kaart met de plek, de routes van alle deelnemers en je eigen route plannen; vertrek is altijd nu. */
export function LinkupRoutes({ linkup, me, initialMode, onSaved }: { linkup: Linkup; me: FriendMe; initialMode?: LinkupMode | null; onSaved: () => void }) {
  const mine = linkup.participants.find((p) => p.userId === me.id)
  const host = useRef<HTMLDivElement>(null)
  const map = useRef<L.Map | null>(null)
  const layer = useRef<L.LayerGroup | null>(null)
  const fitted = useRef(false)
  const pickStart = useRef<(lat: number, lon: number) => void>(() => {})

  const [mode, setMode] = useState<LinkupMode>(initialMode ?? mine?.mode ?? 'foot')
  const [start, setStart] = useState<{ lat: number; lon: number } | null>(mine?.startLat != null && mine.startLon != null ? { lat: mine.startLat, lon: mine.startLon } : null)
  const [avoidLez, setAvoidLez] = useState(mine?.avoidLez ?? false)
  const [ez, setEz] = useState(!!mine?.parkingName)
  const [slug, setSlug] = useState<string | null>(null)
  const [plan, setPlan] = useState<Plan | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [lezBlocked, setLezBlocked] = useState(false)
  const [saved, setSaved] = useState(false)
  const runId = useRef(0)

  pickStart.current = (lat, lon) => {
    setStart({ lat, lon })
    setPlan(null)
    setSaved(false)
  }

  useEffect(() => {
    if (!host.current) return
    const m = L.map(host.current, { center: GENT_CENTER, zoom: 13, minZoom: 5, maxZoom: 18 })
    addThemedBasemap(m)
    layer.current = L.layerGroup().addTo(m)
    map.current = m
    m.on('click', (e: L.LeafletMouseEvent) => pickStart.current(e.latlng.lat, e.latlng.lng))
    return () => {
      m.remove()
      map.current = null
      layer.current = null
    }
  }, [])

  // Tekent de plek, ieders bewaarde route en mijn voorbeeld.
  useEffect(() => {
    const m = map.current
    const group = layer.current
    if (!m || !group) return
    group.clearLayers()
    const bounds = L.latLngBounds([[linkup.lat, linkup.lon]])
    L.marker([linkup.lat, linkup.lon]).bindTooltip(linkup.placeName).addTo(group)

    const draw = (segments: LinkupRouteSegment[], color: string, label: string, dashedAll = false) => {
      for (const seg of segments) {
        if (seg.points.length < 2) continue
        const pts = seg.points.map(([lat, lon]) => [lat, lon] as [number, number])
        L.polyline(pts, { color, weight: 5, opacity: 0.85, dashArray: dashedAll || seg.kind === 'walk' ? '2 8' : undefined }).bindTooltip(label).addTo(group)
        pts.forEach((p) => bounds.extend(p))
      }
    }
    linkup.participants.forEach((p, i) => {
      if (p.userId === me.id && plan) return
      draw(participantRoute(p), PALETTE[i % PALETTE.length], `${p.username} · ${p.mode ? MODE_LABEL[p.mode] : ''}`)
    })
    if (plan) draw(plan.segments, PALETTE[Math.max(0, linkup.participants.findIndex((p) => p.userId === me.id)) % PALETTE.length], 'Jouw route')
    if (start) {
      L.circleMarker([start.lat, start.lon], { radius: 7, color: '#111', fillColor: '#fff', fillOpacity: 1, weight: 3 }).bindTooltip('Jouw start').addTo(group)
      bounds.extend([start.lat, start.lon])
    }
    if (!fitted.current || plan) {
      m.fitBounds(bounds, { padding: [30, 30], maxZoom: 16 })
      fitted.current = true
    }
  }, [linkup, plan, start, me.id])

  async function calculate(nextSlug: string | null = slug, begin = start, nextEz = ez): Promise<Plan | null> {
    if (!begin) return null
    const run = ++runId.current
    setBusy(true)
    setError(null)
    setLezBlocked(false)
    setSaved(false)
    try {
      const result = await planRoute(linkup, mode, begin, avoidLez, nextEz, nextSlug)
      if (run !== runId.current) return null
      setPlan(result)
      return result
    } catch (err) {
      if (run !== runId.current) return null
      setPlan(null)
      setLezBlocked(mode === 'car' && err instanceof ApiError && err.code === 'lez')
      setError(err instanceof Error ? err.message : 'De route kon niet worden berekend.')
      return null
    } finally {
      if (run === runId.current) setBusy(false)
    }
  }

  async function useMyLocation() {
    setError(null)
    try {
      const here = await currentPosition()
      setStart(here)
      setPlan(null)
      await calculate(slug, here)
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Je locatie is niet beschikbaar.')
    }
  }

  async function save(p: Plan | null = plan) {
    if (!p) return
    setBusy(true)
    setError(null)
    try {
      await api.friends.linkups.travel(linkup.id, {
        mode: p.mode,
        durationMinutes: Math.max(0, (p.arriveAt.getTime() - Date.now()) / 60_000),
        startLat: p.start.lat,
        startLon: p.start.lon,
        avoidLez: p.avoidLez,
        parkingName: p.parkingName,
        route: p.segments,
      })
      setSaved(true)
      onSaved()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Bewaren is mislukt.')
    } finally {
      setBusy(false)
    }
  }

  /** Rekent de bewaarde route opnieuw vanaf nu en bewaart de nieuwe aankomst. */
  async function recalculate() {
    const fresh = await calculate()
    if (fresh) await save(fresh)
  }

  const changeMode = (next: LinkupMode) => {
    setMode(next)
    setPlan(null)
    setLezBlocked(false)
    setSaved(false)
    if (next !== 'car') setEz(false)
  }
  const useEzPark = () => {
    setEz(true)
    setLezBlocked(false)
    setError(null)
    void calculate(null, start, true)
  }

  const candidates = linkup.participants.filter((p) => p.mode && !p.arrivedAtUtc && p.status === 'accepted')
  const [openId, setOpenId] = useState<string | null>(null)

  return (
    <div className="linkup-routes">
      <div ref={host} className="linkup-map" />
      <p className="note" style={{ margin: '6px 0' }}>Klik op de kaart om je startpunt te kiezen{navigator.geolocation ? ' of gebruik je locatie' : ''}.</p>

      <div className="mode-picker" role="radiogroup" aria-label="Hoe ga je?">
        {MODES.map((m) => (
          <label key={m} className="mode-option">
            <input type="radio" name={`linkup-route-mode-${linkup.id}`} checked={mode === m} onChange={() => changeMode(m)} />
            <span className="mode-chip">{MODE_LABEL[m]}</span>
          </label>
        ))}
      </div>

      {mode === 'car' && (
        <div className="linkup-car-options">
          <label className="linkup-choice"><input type="checkbox" checked={avoidLez} onChange={(e) => { setAvoidLez(e.target.checked); setPlan(null); setLezBlocked(false) }} /> Controleer de LEZ</label>
          <label className="linkup-choice"><input type="checkbox" checked={ez} onChange={(e) => { setEz(e.target.checked); setPlan(null); setLezBlocked(false) }} /> EZ Park (auto buiten de LEZ parkeren)</label>
        </div>
      )}

      <div className="linkup-actions">
        <button className="btn btn-sm" disabled={busy} onClick={() => void useMyLocation()}>Mijn locatie</button>
        <button className="btn btn-primary btn-sm" disabled={busy || !start} onClick={() => void calculate()}>{busy ? 'Berekenen…' : plan ? 'Herbereken' : 'Bereken route'}</button>
        {!plan && mine?.mode && start && !mine.arrivedAtUtc && (
          <button className="btn btn-sm" disabled={busy} onClick={() => void recalculate()} title="Rekent je route opnieuw vanaf nu">Herbereken vanaf nu</button>
        )}
        {plan && <button className="btn btn-primary btn-sm" disabled={busy || saved} onClick={() => void save()}>{saved ? 'Bewaard ✓' : 'Dit is mijn route'}</button>}
      </div>

      {error && !lezBlocked && <div className="linkup-error">{error}</div>}
      {lezBlocked && (
        <div className="linkup-error">
          Deze route komt in de LEZ. <button className="btn btn-sm" onClick={useEzPark}>Gebruik EZ Park</button>
        </div>
      )}

      {plan && (
        <div className="linkup-plan">
          {plan.options.length > 1 && (
            <label className="linkup-choice">
              Parking:{' '}
              <select className="input" value={plan.options.find((o) => o.name === plan.parkingName)?.slug ?? ''} onChange={(e) => { setSlug(e.target.value); void calculate(e.target.value) }}>
                {plan.options.map((o) => <option key={o.slug} value={o.slug}>{o.name} · aankomst {fmt(bestVariant(o).arrivalAt)}</option>)}
              </select>
            </label>
          )}
          <h4 className="linkup-h">Jouw route</h4>
          <RouteOverview
            segments={plan.segments} startLabel="Jouw start" endLabel={linkup.placeName} vervoer={MODE_LABEL[plan.mode]}
            parkingName={plan.parkingName} avoidLez={plan.avoidLez}
            arriveAt={plan.arriveAt} departAt={new Date()}
          />
        </div>
      )}

      {candidates.length > 0 && (
        <div className="linkup-candidates">
          <h4 className="linkup-h">Routes van de deelnemers</h4>
          {candidates.map((p) => {
            const color = PALETTE[linkup.participants.indexOf(p) % PALETTE.length]
            const open = p.userId === openId
            const eta = p.etaAtUtc ? new Date(p.etaAtUtc) : null
            return (
              <div key={p.userId} className="linkup-candidate" style={{ borderLeftColor: color }}>
                <button type="button" className="linkup-candidate-head" aria-expanded={open} onClick={() => setOpenId(open ? null : p.userId)}>
                  <span className="linkup-name"><span className="linkup-dot" style={{ background: color }} />{p.username}{p.userId === me.id ? ' (jij)' : ''}</span>
                  <span className="linkup-state">
                    {MODE_LABEL[p.mode!]}{eta ? ` · aankomst ${fmt(eta)}` : ''}
                    {!p.route?.length ? ' · geen route bewaard' : ''}
                  </span>
                </button>
                {open && (
                  <RouteOverview
                    segments={p.route ?? []} startLabel={`Start van ${p.username}`} endLabel={linkup.placeName} vervoer={MODE_LABEL[p.mode!]}
                    parkingName={p.parkingName} avoidLez={p.avoidLez} arriveAt={eta} departAt={p.departAtUtc ? new Date(p.departAtUtc) : null}
                  />
                )}
              </div>
            )
          })}
        </div>
      )}
    </div>
  )
}
