import * as Location from 'expo-location'
import { useEffect, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { Pressable, StyleSheet, View } from 'react-native'
import { Camera, Map as MapView } from '@maplibre/maplibre-react-native'
import type { CameraRef } from '@maplibre/maplibre-react-native'

import { MapLine } from '@/components/MapLine'
import { DotLabel, PinMarker } from '@/components/MapPins'
import { TransitLegsOverview } from '@/components/TransitLegsOverview'
import type { OverviewLeg } from '@/components/TransitLegsOverview'
import { Banner, Btn, Txt } from '@/components/ui'
import { Radius } from '@/constants/theme'
import { usePalette } from '@/context/ThemeContext'
import { api, ApiError } from '@/lib/api'
import { MODES, MODE_LABEL, PALETTE, bestVariant, planRoute, time } from '@/lib/linkup'
import type { Plan } from '@/lib/linkup'
import { GENT_VIEW, boundsOf, lngLatOf, mapStyleUrl } from '@/lib/map'
import type { FriendMe, Linkup, LinkupMode, LinkupParticipant, LinkupRouteSegment } from '@/lib/types'

const KIND_TO_LEG: Record<string, OverviewLeg['mode']> = { walk: 'walk', drive: 'drive', park: 'park', bus: 'bus', tram: 'tram' }

/** Alleen het uur als het vandaag is, anders met de dag erbij. */
function fmt(value: Date | string): string {
  const d = typeof value === 'string' ? new Date(value) : value
  if (d.toDateString() === new Date().toDateString()) return time(d)
  return `${d.toLocaleDateString('nl-BE', { weekday: 'short', day: 'numeric', month: 'short' })} ${time(d)}`
}

/** Zet bewaarde stukken om naar het tijdlijnoverzicht; leeg als de tijden ontbreken (oudere routes). */
function toLegs(segments: LinkupRouteSegment[]): OverviewLeg[] {
  const legs: OverviewLeg[] = []
  for (const seg of segments) {
    const mode = KIND_TO_LEG[seg.kind]
    if (!mode) continue
    if (!seg.departureAt || !seg.arrivalAt) return []
    legs.push({
      mode, line: seg.line ?? undefined, from: seg.from ?? '', to: seg.to ?? '',
      departureAt: seg.departureAt, arrivalAt: seg.arrivalAt, distanceKm: seg.distanceKm ?? 0, color: seg.color ?? undefined,
    })
  }
  return legs
}

const participantRoute = (p: LinkupParticipant): LinkupRouteSegment[] => (p.arrivedAtUtc ? [] : p.route ?? [])

function SummaryRow({ label, children }: { label: string; children: ReactNode }) {
  return (
    <View style={{ flexDirection: 'row', justifyContent: 'space-between', gap: 12 }}>
      <Txt variant="muted">{label}</Txt>
      <Txt variant="strong" style={{ flexShrink: 1, textAlign: 'right' }}>{children}</Txt>
    </View>
  )
}

/** Het routeoverzicht zoals in de routeplanner: tijdlijn met stukken, plus de feiten eronder. */
function RouteOverview({ segments, vervoer, parkingName, avoidLez, arriveAt, departAt }: {
  segments: LinkupRouteSegment[]; vervoer: string; parkingName?: string | null; avoidLez?: boolean
  arriveAt: Date | null; departAt: Date | null
}) {
  const legs = toLegs(segments)
  const km = segments.reduce((sum, s) => sum + (s.distanceKm ?? 0), 0)
  return (
    <View style={{ gap: 12 }}>
      {legs.length > 0 && <TransitLegsOverview legs={legs} />}
      <View style={{ gap: 6 }}>
        <SummaryRow label="Vervoer">{vervoer}</SummaryRow>
        {departAt && <SummaryRow label="Vertrek">{fmt(departAt)}</SummaryRow>}
        {arriveAt && <SummaryRow label="Aankomst">{fmt(arriveAt)}</SummaryRow>}
        {km > 0 && <SummaryRow label="Afstand">{`${km.toFixed(1)} km`}</SummaryRow>}
        {parkingName && <SummaryRow label="Parkeren (EZ Park)">{parkingName}</SummaryRow>}
        {avoidLez && <SummaryRow label="LEZ">gecontroleerd</SummaryRow>}
      </View>
    </View>
  )
}

function Choice({ label, on, onPress }: { label: string; on: boolean; onPress: () => void }) {
  const p = usePalette()
  return (
    <Pressable accessibilityRole="checkbox" accessibilityState={{ checked: on }} onPress={onPress} style={{ flexDirection: 'row', alignItems: 'center', gap: 8 }}>
      <View style={{ width: 20, height: 20, borderRadius: 5, borderWidth: 1.5, borderColor: on ? p.brand : p.borderStrong, backgroundColor: on ? p.brand : p.surface, alignItems: 'center', justifyContent: 'center' }}>
        {on && <Txt variant="small" style={{ color: p.brandInk, fontWeight: '700', lineHeight: 16 }}>✓</Txt>}
      </View>
      <Txt style={{ flex: 1 }}>{label}</Txt>
    </Pressable>
  )
}

/** Kaart met de plek, de routes van alle deelnemers en je eigen route plannen; vertrek is altijd nu. */
export function LinkupRoutes({ linkup, me, onSaved }: { linkup: Linkup; me: FriendMe; onSaved: () => void }) {
  const p = usePalette()
  const mine = linkup.participants.find((x) => x.userId === me.id)
  const camera = useRef<CameraRef>(null)
  const fitted = useRef(false)
  const runId = useRef(0)
  const [mapReady, setMapReady] = useState(false)

  const [mode, setMode] = useState<LinkupMode>(mine?.mode ?? 'foot')
  const [start, setStart] = useState<{ lat: number; lon: number } | null>(mine?.startLat != null && mine.startLon != null ? { lat: mine.startLat, lon: mine.startLon } : null)
  const [avoidLez, setAvoidLez] = useState(mine?.avoidLez ?? false)
  const [ez, setEz] = useState(!!mine?.parkingName)
  const [slug, setSlug] = useState<string | null>(null)
  const [plan, setPlan] = useState<Plan | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [lezBlocked, setLezBlocked] = useState(false)
  const [saved, setSaved] = useState(false)
  const [openId, setOpenId] = useState<string | null>(null)

  const myIndex = Math.max(0, linkup.participants.findIndex((x) => x.userId === me.id))

  // Past de kaart aan op de plek, je start en de getekende routes; de eerste keer ook zonder plan.
  useEffect(() => {
    if (!mapReady || !camera.current) return
    if (fitted.current && !plan) return
    fitted.current = true
    const pts: [number, number][] = [lngLatOf(linkup.lat, linkup.lon)]
    if (start) pts.push(lngLatOf(start.lat, start.lon))
    for (const x of linkup.participants) {
      if (x.userId === me.id && plan) continue
      for (const seg of participantRoute(x)) for (const [lat, lon] of seg.points) pts.push(lngLatOf(lat!, lon!))
    }
    if (plan) for (const seg of plan.segments) for (const [lat, lon] of seg.points) pts.push(lngLatOf(lat!, lon!))
    if (pts.length === 1) camera.current.easeTo({ center: pts[0], zoom: 15, duration: 300 })
    else camera.current.fitBounds(boundsOf(pts), { padding: { top: 30, right: 30, bottom: 30, left: 30 }, duration: 300 })
  }, [mapReady, plan, start, linkup, me.id])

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

  async function locateMe() {
    setError(null)
    try {
      const perm = await Location.requestForegroundPermissionsAsync()
      if (!perm.granted) throw new Error('Geef de app toestemming voor locatie in de instellingen van je toestel.')
      const pos = await Location.getCurrentPositionAsync({ accuracy: Location.Accuracy.Balanced })
      const here = { lat: pos.coords.latitude, lon: pos.coords.longitude }
      setStart(here)
      setPlan(null)
      await calculate(slug, here)
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Je locatie is niet beschikbaar.')
    }
  }

  async function save(chosen: Plan | null = plan) {
    if (!chosen) return
    setBusy(true)
    setError(null)
    try {
      await api.friends.linkups.travel(linkup.id, {
        mode: chosen.mode,
        durationMinutes: Math.max(0, (chosen.arriveAt.getTime() - Date.now()) / 60_000),
        startLat: chosen.start.lat,
        startLon: chosen.start.lon,
        avoidLez: chosen.avoidLez,
        parkingName: chosen.parkingName,
        route: chosen.segments,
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

  const candidates = linkup.participants.filter((x) => x.mode && !x.arrivedAtUtc && x.status === 'accepted')

  return (
    <View style={{ gap: 12 }}>
      <View style={[styles.map, { borderColor: p.border, backgroundColor: p.surface3 }]}>
        <MapView
          style={StyleSheet.absoluteFill}
          mapStyle={mapStyleUrl(p.scheme)}
          compass={false}
          onDidFinishLoadingMap={() => setMapReady(true)}
          onPress={(e) => {
            const [lon, lat] = e.nativeEvent.lngLat
            setStart({ lat, lon })
            setPlan(null)
            setSaved(false)
          }}>
          <Camera ref={camera} initialViewState={GENT_VIEW} maxZoom={18} />
          {linkup.participants.map((x, i) => (x.userId === me.id && plan ? null : participantRoute(x).map((seg, j) => seg.points.length < 2 ? null : (
            <MapLine
              key={`${x.userId}-${j}`}
              id={`linkup-route-${x.userId}-${j}`}
              points={seg.points.map(([lat, lon]) => lngLatOf(lat!, lon!))}
              color={PALETTE[i % PALETTE.length]!}
              width={5}
              dash={seg.kind === 'walk' ? [1, 2] : undefined}
            />
          ))))}
          {plan?.segments.map((seg, j) => seg.points.length < 2 ? null : (
            <MapLine
              key={`mine-${j}`}
              id={`linkup-plan-${j}`}
              points={seg.points.map(([lat, lon]) => lngLatOf(lat!, lon!))}
              color={PALETTE[myIndex % PALETTE.length]!}
              width={6}
              dash={seg.kind === 'walk' ? [1, 2] : undefined}
            />
          ))}
          <PinMarker id="linkup-place" lat={linkup.lat} lon={linkup.lon} anchor="bottom"><DotLabel label="Eind" /></PinMarker>
          {start && <PinMarker id="linkup-start" lat={start.lat} lon={start.lon} anchor="bottom"><DotLabel label="Start" /></PinMarker>}
        </MapView>
      </View>
      <Txt variant="smallMuted">Tik op de kaart om je startpunt te kiezen of gebruik je locatie.</Txt>

      <View style={{ flexDirection: 'row', flexWrap: 'wrap', gap: 8 }}>
        {MODES.map((m) => {
          const on = mode === m
          return (
            <Pressable
              key={m}
              accessibilityRole="radio"
              accessibilityState={{ selected: on }}
              onPress={() => changeMode(m)}
              style={{ paddingVertical: 7, paddingHorizontal: 12, borderRadius: Radius.sm, borderWidth: 1.5, borderColor: on ? p.brand : p.border, backgroundColor: on ? p.brandSoft : p.surface2 }}>
              <Txt variant="strong" style={{ color: on ? p.brandStrong : p.ink }}>{MODE_LABEL[m]}</Txt>
            </Pressable>
          )
        })}
      </View>

      {mode === 'car' && (
        <View style={{ gap: 8 }}>
          <Choice label="Controleer de LEZ" on={avoidLez} onPress={() => { setAvoidLez(!avoidLez); setPlan(null); setLezBlocked(false) }} />
          <Choice label="EZ Park (auto buiten de LEZ parkeren)" on={ez} onPress={() => { setEz(!ez); setPlan(null); setLezBlocked(false) }} />
        </View>
      )}

      <View style={{ flexDirection: 'row', flexWrap: 'wrap', gap: 8 }}>
        <Btn size="sm" label="Mijn locatie" disabled={busy} onPress={() => void locateMe()} />
        <Btn size="sm" variant="primary" label={busy ? 'Berekenen…' : plan ? 'Herbereken' : 'Bereken route'} disabled={busy || !start} onPress={() => void calculate()} />
        {!plan && mine?.mode && start && !mine.arrivedAtUtc && (
          <Btn size="sm" label="Herbereken vanaf nu" disabled={busy} onPress={() => void recalculate()} />
        )}
        {plan && <Btn size="sm" variant="primary" label={saved ? 'Bewaard ✓' : 'Dit is mijn route'} disabled={busy || saved} onPress={() => void save()} />}
      </View>

      {error && !lezBlocked && <Banner style={{ marginBottom: 0 }}>{error}</Banner>}
      {lezBlocked && (
        <Banner style={{ marginBottom: 0 }}>
          Deze route komt in de LEZ.{' '}
          <Txt style={{ color: p.brand, fontWeight: '700' }} onPress={useEzPark}>Gebruik EZ Park</Txt>
        </Banner>
      )}

      {plan && (
        <View style={{ gap: 10 }}>
          {plan.options.length > 1 && (
            <View style={{ gap: 6 }}>
              <Txt variant="strong">Parking</Txt>
              {plan.options.map((o) => {
                const on = o.name === plan.parkingName
                return (
                  <Pressable
                    key={o.slug}
                    accessibilityRole="radio"
                    accessibilityState={{ selected: on }}
                    onPress={() => { setSlug(o.slug); void calculate(o.slug) }}
                    style={{ padding: 10, borderRadius: Radius.sm, borderWidth: 1.5, borderColor: on ? p.brand : p.border, backgroundColor: on ? p.brandSoft : p.surface2 }}>
                    <Txt variant="strong">{o.name}</Txt>
                    <Txt variant="smallMuted">{`aankomst ${fmt(bestVariant(o).arrivalAt)}`}</Txt>
                  </Pressable>
                )
              })}
            </View>
          )}
          <Txt variant="h3">Jouw route</Txt>
          <RouteOverview segments={plan.segments} vervoer={MODE_LABEL[plan.mode]} parkingName={plan.parkingName} avoidLez={plan.avoidLez} arriveAt={plan.arriveAt} departAt={new Date()} />
        </View>
      )}

      {candidates.length > 0 && (
        <View style={{ gap: 8 }}>
          <Txt variant="h3">Routes van de deelnemers</Txt>
          {candidates.map((x) => {
            const color = PALETTE[linkup.participants.indexOf(x) % PALETTE.length]!
            const open = x.userId === openId
            const eta = x.etaAtUtc ? new Date(x.etaAtUtc) : null
            return (
              <View key={x.userId} style={{ borderLeftWidth: 4, borderLeftColor: color, backgroundColor: p.surface2, borderRadius: Radius.sm, padding: 10, gap: 10 }}>
                <Pressable accessibilityRole="button" accessibilityState={{ expanded: open }} onPress={() => setOpenId(open ? null : x.userId)}>
                  <Txt variant="strong">{`${x.username}${x.userId === me.id ? ' (jij)' : ''}`}</Txt>
                  <Txt variant="smallMuted">
                    {`${MODE_LABEL[x.mode!]}${eta ? ` · aankomst ${fmt(eta)}` : ''}${x.route?.length ? '' : ' · geen route bewaard'}`}
                  </Txt>
                </Pressable>
                {open && (
                  <RouteOverview
                    segments={x.route ?? []} vervoer={MODE_LABEL[x.mode!]} parkingName={x.parkingName} avoidLez={x.avoidLez}
                    arriveAt={eta} departAt={x.departAtUtc ? new Date(x.departAtUtc) : null}
                  />
                )}
              </View>
            )
          })}
        </View>
      )}
    </View>
  )
}

const styles = StyleSheet.create({
  map: { height: 280, borderRadius: 12, overflow: 'hidden', borderWidth: 1 },
})
