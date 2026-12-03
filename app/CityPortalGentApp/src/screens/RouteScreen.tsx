import { useLocalSearchParams, useRouter } from 'expo-router'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Pressable, View } from 'react-native'

import { BottomSheet } from '@/components/BottomSheet'
import { useEzPark } from '@/components/EzParkPanel'
import { TransitLegsOverview } from '@/components/TransitLegsOverview'
import type { OverviewLeg } from '@/components/TransitLegsOverview'
import type { EzOverlay } from '@/components/EzParkPanel'
import { Icon } from '@/components/Icon'
import { LinkupButton } from '@/components/LinkupDialog'
import type { IconName } from '@/components/Icon'
import { ParkingMap } from '@/components/ParkingMap'
import type { MapEvent } from '@/components/ParkingMap'
import { RentalBikesPanel } from '@/components/RentalBikesPanel'
import { ChargingStationsMobile } from '@/components/ChargingStationsMobile'
import type { ChargingStation } from '@/lib/chargingStations'
import { TransitDeparturesPanel } from '@/components/TransitDeparturesPanel'
import { GarageRate, ManualRateInfo, StreetRate } from '@/components/RateInfo'
import { useRouteInputs } from '@/components/RouteInputs'
import type { RoutePoint } from '@/components/RouteInputs'
import { Banner, Btn, Card, Fact, ToggleCard, Txt, PageHead } from '@/components/ui'
import { SkeletonCard, SkeletonLoader } from '@/components/SkeletonLoader'
import { StatBox, DataGrid, DetailItem, Section, Badge, ValueDisplay } from '@/components/DataDisplay'
import { useSlideInAnimation } from '@/hooks/useAnimations'
import { Radius } from '@/constants/theme'
import { useApp } from '@/context/AppContext'
import { usePersistedFlag } from '@/hooks/usePersistedFlag'
import { usePalette } from '@/context/ThemeContext'
import { api, ApiError } from '@/lib/api'
import { locatePlace } from '@/lib/eventGeo'
import { distanceMeters, fetchRentalBikes, openRentalBike, rentalCostLabel } from '@/lib/rentalBikes'
import type { RentalBike } from '@/lib/rentalBikes'
import { GENT_CENTER } from '@/lib/map'
import { transitFareLabel } from '@/lib/fare'
import type { EzParkLeg, Friend, GentEvent, Hotspot, RoutePlanResult, TransitRouteResult, TransitStop } from '@/lib/types'

type Mode = 'foot' | 'bike' | 'car' | 'transit'

const MODES: { key: Mode; label: string; icon: IconName }[] = [
  { key: 'foot', label: 'Te voet', icon: 'foot' },
  { key: 'bike', label: 'Fiets', icon: 'bike' },
  { key: 'car', label: 'Auto', icon: 'car' },
  { key: 'transit', label: 'OV', icon: 'transit' },
]

const API_MODE = { foot: 'foot-walking', bike: 'cycling-regular', car: 'car' } as const
const MODE_LABEL: Record<Mode, string> = { foot: 'Te voet', bike: 'Fiets', car: 'Auto', transit: 'OV' }

const time = (d: Date) => `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`

function ModePicker({ value, onChange }: { value: Mode; onChange: (m: Mode) => void }) {
  const p = usePalette()
  return (
    <View accessibilityRole="radiogroup" accessibilityLabel="Vervoermiddel" style={{ flexDirection: 'row', gap: 6 }}>
      {MODES.map((m) => {
        const on = value === m.key
        return (
          <Pressable
            key={m.key}
            accessibilityRole="radio"
            accessibilityState={{ selected: on }}
            onPress={() => onChange(m.key)}
            style={{
              flex: 1,
              flexDirection: 'row',
              alignItems: 'center',
              justifyContent: 'center',
              gap: 4,
              paddingVertical: 7,
              paddingHorizontal: 4,
              borderRadius: Radius.full,
              borderWidth: 1,
              borderColor: on ? p.brand : p.borderStrong,
              backgroundColor: on ? p.brandSoft : p.surface,
            }}>
            <Icon name={m.icon} size={18} color={on ? p.brandStrong : p.ink2} />
            <Txt variant="small" style={{ color: on ? p.brandStrong : p.ink2, fontWeight: '600' }}>{m.label}</Txt>
          </Pressable>
        )
      })}
    </View>
  )
}

export function RouteScreen() {
  const p = usePalette()
  const { parkings } = useApp()
  const params = useLocalSearchParams<{ destPlace?: string; destName?: string; n?: string; linkupChat?: string; linkupChatName?: string }>()
  const router = useRouter()
  const [pickedEvent, setPickedEvent] = useState<{ id: string; lat: number; lon: number } | null>(null)
  const [containerH, setContainerH] = useState(0)
  const [plannerBottom, setPlannerBottom] = useState(0)
  const [planning, setPlanning] = useState(false)
  const [showLez, setShowLez] = usePersistedFlag('parkinggent.route.lez')
  const [error, setError] = useState<string | null>(null)
  const [route, setRoute] = useState<RoutePlanResult | null>(null)
  const [transitRoute, setTransitRoute] = useState<TransitRouteResult | null>(null)
  const [mode, setMode] = useState<Mode>('foot')
  const [showRentalBikes, setShowRentalBikes] = useState(true)
  const [rentalBikes, setRentalBikes] = useState<RentalBike[]>([])
  const [rentalBikesLoading, setRentalBikesLoading] = useState(false)
  const [rentalBikesError, setRentalBikesError] = useState<string | null>(null)
  const [selectedRentalBikeId, setSelectedRentalBikeId] = useState<string | null>(null)
  const [transitStops, setTransitStops] = useState<TransitStop[]>([])
  const [selectedStopId, setSelectedStopId] = useState<string | null>(null)
  // Met een gekozen deelfiets: eerst te voet naar de fiets (walk), daarna met de fiets naar de bestemming (ride).
  const [bikeTrip, setBikeTrip] = useState<{ walk: RoutePlanResult; ride: RoutePlanResult } | null>(null)
  const [rentalBikeOpenError, setRentalBikeOpenError] = useState<string | null>(null)
  const [userPosition, setUserPosition] = useState<{ lat: number; lon: number } | null>(null)
  const [focusLocation, setFocusLocation] = useState<{ lat: number; lon: number } | null>(null)
  const [ezOn, setEzOn] = useState(false)
  // EZ Park hoort bij het auto-tabblad; de gekozen stand wordt onthouden en bij het openen van dat tabblad hersteld.
  const [ezPref, setEzPref] = usePersistedFlag('parkinggent.route.ezpark')
  const [carOpen, setCarOpen] = useState(0)
  const [stopOpen, setStopOpen] = useState(0)
  const [lezBlocked, setLezBlocked] = useState(false)
  const [ezOverlay, setEzOverlay] = useState<EzOverlay | null>(null)
  const [mapClick, setMapClick] = useState<{ lat: number; lon: number; n: number } | null>(null)
  const [ezPick, setEzPick] = useState<{ slug: string; n: number } | null>(null)
  const [showChargingStations, setShowChargingStations] = usePersistedFlag('parkinggent.route.charging')
  const [chargingStations, setChargingStations] = useState<ChargingStation[]>([])
  const [chargingSelected, setChargingSelected] = useState<string | null>(null)

  const carParkings = useMemo(() => parkings.filter((x) => x.kind !== 'bicycle'), [parkings])
  // Parkings staan alleen op de kaart als EZ Park aan staat; de parkings uit het EZ Park-voorstel
  // hebben al een eigen P-speld, dus die tekenen we hier niet dubbel.
  const mapParkings = useMemo(() => {
    const proposed = new Set((ezOverlay?.parks ?? []).map((k) => k.slug))
    return carParkings.filter((c) => !proposed.has(c.slug))
  }, [carParkings, ezOverlay])
  const weekEvents = useWeekEvents()
  const hotspots = useHotspots()
  const friendsOnMap = useFriendsOnMap()
  const submit = useRef<() => void>(() => undefined)
  const endSelection = useRef<(target: RoutePoint | string) => void>(() => undefined)
  const endGeocodeRequest = useRef(0)
  const inputs = useRouteInputs(carParkings, mapClick, () => submit.current(), (target) => endSelection.current(target), setFocusLocation)
  const { start, end } = inputs
  const onUserPosition = useCallback((position: { lat: number; lon: number } | null) => setUserPosition(position), [])
  const rentalBikeOrigin = useMemo(
    () => userPosition ?? (start ? { lat: start.lat, lon: start.lon } : { lat: GENT_CENTER[0], lon: GENT_CENTER[1] }),
    [userPosition, start?.lat, start?.lon],
  )
  const rentalBikeSortLabel = userPosition ? 'je locatie' : start ? 'je route-start' : 'Gent centrum'
  const nearbyRentalBikes = useMemo(
    () => rentalBikes
      .map((bike) => ({ ...bike, distanceMeters: distanceMeters(rentalBikeOrigin, bike) }))
      .sort((a, b) => a.distanceMeters - b.distanceMeters || a.provider.localeCompare(b.provider) || a.id.localeCompare(b.id))
      .slice(0, 10),
    [rentalBikes, rentalBikeOrigin],
  )

  useEffect(() => {
    if (mode !== 'bike' || !showRentalBikes) return
    const controller = new AbortController()
    let cancelled = false
    void fetchRentalBikes(controller.signal)
      .then((bikes) => {
        if (!cancelled) setRentalBikes(bikes)
      })
      .catch((err: unknown) => {
        if (cancelled) return
        setRentalBikes([])
        setRentalBikesError(err instanceof Error ? err.message : 'Deelfietsen konden niet worden geladen.')
      })
      .finally(() => {
        if (!cancelled) setRentalBikesLoading(false)
      })
    return () => {
      cancelled = true
      controller.abort()
    }
  }, [mode, showRentalBikes])

  // Komt de bezoeker van een evenement, dan staat de bestemming al ingevuld.
  const chooseEnd = useRef(inputs.chooseEnd)
  useEffect(() => {
    chooseEnd.current = inputs.chooseEnd
  })
  const { destPlace, destName, n: destN } = params
  useEffect(() => {
    if (!destPlace || !destName) return
    let cancelled = false
    void locatePlace(destPlace).then((at) => {
      if (cancelled) return
      if (at) chooseEnd.current({ lat: at.lat, lon: at.lon, label: destName })
      else setError(`De locatie van "${destName}" kon niet worden gevonden.`)
    })
    return () => { cancelled = true }
  }, [destPlace, destName, destN])

  const routeOverlay = useMemo(() => {
    if (!route || !start || !end) return null
    return {
      start: { lat: start.lat, lon: start.lon, label: start.label },
      end: { lat: end.lat, lon: end.lon, label: end.label },
      mode: route.mode,
      points: (bikeTrip ? bikeTrip.ride : route).coordinates.map(([lon, lat]) => ({ lat: lat!, lon: lon! })),
      walkPoints: bikeTrip?.walk.coordinates.map(([lon, lat]) => ({ lat: lat!, lon: lon! })),
    }
  }, [route, bikeTrip, start, end])

  const transitOverlay = useMemo<EzOverlay | null>(() => {
    if (!transitRoute || !start || !end) return null
    const legs: EzParkLeg[] = transitRoute.legs.map((l) => ({
      mode: l.mode,
      line: l.line,
      from: l.from,
      to: l.to,
      departureAt: l.departureAt,
      arrivalAt: l.arrivalAt,
      distanceKm: l.distanceKm,
      coordinates: l.coordinates,
      color: l.color,
    }))
    return { start, end, legs, variant: null, parkingName: null, parks: [] }
  }, [transitRoute, start, end])

  const markerOverlay = useMemo<EzOverlay>(
    () => ({ start, end, legs: [], variant: null, parkingName: null, parks: [] }),
    [start, end],
  )

  function changeMode(next: Mode) {
    if (next === 'car' && mode !== 'car') setCarOpen((n) => n + 1)
    if (next !== mode) {
      setRentalBikesLoading(next === 'bike' && showRentalBikes)
      setRentalBikesError(null)
    }
    setMode(next)
    setSelectedRentalBikeId(null)
    setRentalBikeOpenError(null)
    setRoute(null)
    setBikeTrip(null)
    setTransitRoute(null)
    setError(null)
    setLezBlocked(false)
    if (next !== mode) setEzOn(next === 'car' && ezPref && !showChargingStations)
  }

  const departAt = useMemo(
    // eslint-disable-next-line react-hooks/purity
    () => new Date(Date.now() + inputs.departInMinutes() * 60000),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [route, inputs.departTime],
  )
  const arriveAt = route ? new Date(departAt.getTime() + route.durationMinutes * 60000) : null

  const carLegs = useMemo<OverviewLeg[]>(() => {
    if (mode !== 'car' || !route || route.lezRestricted || !arriveAt) return []
    const from = start?.label ?? 'Start'
    const to = end?.label ?? 'Destination'
    const legs: OverviewLeg[] = [{
      mode: 'drive',
      from,
      to,
      departureAt: departAt.toISOString(),
      arrivalAt: arriveAt.toISOString(),
      distanceKm: route.distanceKm,
    }]
    const parkingName = route.destinationGarage?.name ?? route.destinationParking?.name
    if (parkingName) {
      legs.push({ mode: 'park', from: parkingName, to: parkingName, departureAt: arriveAt.toISOString(), arrivalAt: arriveAt.toISOString(), distanceKm: 0 })
    }
    return legs
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mode, route, departAt, start?.label, end?.label])

  async function handlePlan(target?: RoutePoint | string, forMode: Mode = mode) {
    setPlanning(true)
    setError(null)
    setLezBlocked(false)

    try {
      const [from, dest] = await Promise.all([
        inputs.resolveStart(),
        typeof target === 'string' ? api.geocode(target) : target ?? inputs.resolveEnd(),
      ])
      if (typeof target === 'string') inputs.chooseEnd(dest, false)
      if (forMode === 'transit') {
        setRoute(null)
        setBikeTrip(null)
        setTransitRoute(null)
        setTransitRoute(await api.transit.route({ startLat: from.lat, startLon: from.lon, endLat: dest.lat, endLon: dest.lon, departInMinutes: inputs.departInMinutes() }))
        return
      }
      const bike = forMode === 'bike' && showRentalBikes
        ? rentalBikes.find((item) => item.id === selectedRentalBikeId)
        : undefined
      if (bike) {
        const [walk, ride] = await Promise.all([
          api.routePlan({ startLat: from.lat, startLon: from.lon, endLat: bike.lat, endLon: bike.lon, mode: 'foot-walking', checkLez: false }),
          api.routePlan({ startLat: bike.lat, startLon: bike.lon, endLat: dest.lat, endLon: dest.lon, mode: 'cycling-regular', checkLez: false }),
        ])
        setBikeTrip({ walk, ride })
        setRoute({
          ...ride,
          distanceKm: walk.distanceKm + ride.distanceKm,
          durationMinutes: walk.durationMinutes + ride.durationMinutes,
          routeSummary: `Te voet naar de ${bike.provider}-deelfiets (${walk.distanceKm.toFixed(1)} km, ${Math.round(walk.durationMinutes)} min), daarna met de fiets naar de bestemming (${ride.distanceKm.toFixed(1)} km, ${Math.round(ride.durationMinutes)} min).`,
        })
        return
      }
      const result = await api.routePlan({
        startLat: from.lat,
        startLon: from.lon,
        endLat: dest.lat,
        endLon: dest.lon,
        mode: API_MODE[forMode],
        checkLez: forMode === 'car' && showLez,
      })
      setBikeTrip(null)
      setRoute(result)
    } catch (err) {
      setLezBlocked(forMode === 'car' && err instanceof ApiError && err.code === 'lez')
      setError(err instanceof Error ? err.message : 'De route kon niet worden berekend.')
    } finally {
      setPlanning(false)
    }
  }

  // Kiezen van een vervoermiddel berekent meteen de route met dat vervoermiddel.
  useEffect(() => {
    if (mode !== 'transit') { setSelectedStopId(null); return }
    if (transitStops.length > 0) return
    let alive = true
    api.transit.stops().then((s) => { if (alive) setTransitStops(s) }).catch(() => {})
    return () => { alive = false }
  }, [mode, transitStops.length])

  const selectedStop = transitStops.find((s) => s.id === selectedStopId) ?? null

  function selectMode(next: Mode) {
    const useEz = next === 'car' && (next !== mode || ezOn)
    changeMode(next)
    if (!inputs.hasStart || !inputs.hasEnd) return
    // Wisselen naar auto plant via het effect hieronder, zodat het met de nieuwe instellingen rekent.
    if (next === 'car' && next !== mode) return
    if (useEz) void ez.plan()
    else void handlePlan(undefined, next)
  }

  // Wijzigen van LEZ of EZ Park in het auto-tabblad zoekt meteen opnieuw.
  const firstRun = useRef(true)
  useEffect(() => {
    if (firstRun.current) {
      firstRun.current = false
      return
    }
    if (mode !== 'car' || !inputs.hasStart || !inputs.hasEnd) return
    if (ezOn) void ez.plan()
    else void handlePlan(undefined, 'car')
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [mode, ezOn, showLez])

  // Een deelfiets kiezen (of de keuze opheffen) herberekent de route: eerst naar de fiets, dan naar de bestemming.
  useEffect(() => {
    if (mode !== 'bike' || !start || !end) return
    if (!selectedRentalBikeId && !bikeTrip) return
    void handlePlan(undefined, 'bike')
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selectedRentalBikeId])

  // Wordt het startpunt ingevuld terwijl de bestemming al bekend is, dan wordt meteen berekend.
  useEffect(() => {
    if (!start || !end) return
    if (mode !== 'car' || !ezOn) void handlePlan(undefined, mode)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [start])

  useEffect(() => {
    if (mode === 'car' && ezOn && start && end) void ez.plan()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [start, end])

  useEffect(() => {
    submit.current = () => selectMode(mode)
    endSelection.current = (target) => {
      const requestId = ++endGeocodeRequest.current
      if (ezOn && typeof target === 'string') {
        setError(null)
        void api.geocode(target).then((point) => {
          if (requestId === endGeocodeRequest.current) inputs.chooseEnd(point, false)
        }).catch((err: unknown) => {
          if (requestId === endGeocodeRequest.current)
            setError(err instanceof Error ? err.message : 'De bestemming kon niet worden gevonden.')
        })
      } else if (!ezOn && inputs.hasStart) void handlePlan(target)
    }
  })

  function pickEvent(item: MapEvent) {
    const point = { lat: item.lat, lon: item.lon, label: item.event.name }
    inputs.chooseEnd(point)
    setPickedEvent({ id: item.event.id, lat: item.lat, lon: item.lon })
  }

  // Komt de bezoeker uit een chat om een linkup te plannen, dan wordt de gekozen bestemming de plek.
  const { linkupChat, linkupChatName } = params
  const linkupEventId = end && pickedEvent && pickedEvent.lat === end.lat && pickedEvent.lon === end.lon ? pickedEvent.id : null
  function confirmLinkup() {
    if (!linkupChat || !end) return
    router.setParams({ linkupChat: undefined, linkupChatName: undefined })
    router.navigate({
      pathname: '/chat/[id]',
      params: {
        id: linkupChat, draftName: end.label, draftLat: String(end.lat), draftLon: String(end.lon),
        draftEvent: linkupEventId ?? '', n: String(Date.now()),
      },
    })
  }

  function startEzPark() {
    setError(null)
    setLezBlocked(false)
    setEzOn(true)
    setEzPref(true)
    // EZ Park en laadpalen sluiten elkaar uit.
    setShowChargingStations(false)
  }

  const toggles = mode !== 'car' ? null : (
    <View style={{ gap: 10 }}>
      <ToggleCard
        label="Lage-emissiezone"
        description="Toon de zone en vermijd ze bij het plannen"
        value={showLez}
        onValueChange={(v) => { setShowLez(v); setError(null) }}
      />
      <ToggleCard
        label="Laadpalen (EV)"
        description="Toon laadpunten bij je bestemming"
        value={showChargingStations}
        onValueChange={(v) => {
          setShowChargingStations(v)
          if (v) {
            setEzPref(false)
            setEzOn(false)
          }
        }}
      />
      <ToggleCard
        label="EZ Park"
        description="Parkeer buiten het centrum en ga verder te voet of met het OV"
        value={ezOn}
        onValueChange={(v) => {
          setEzPref(v)
          if (v) startEzPark()
          else setEzOn(false)
        }}
      />
    </View>
  )
  const rentalBikeToggle = mode === 'bike' ? (
    <ToggleCard
      label="Toon Dott- en Bolt-deelfietsen"
      description="Kies een deelfiets in de buurt van je start"
      value={showRentalBikes}
      onValueChange={(value) => {
        setShowRentalBikes(value)
        setRentalBikesLoading(value)
        setRentalBikesError(null)
        if (!value) {
          setSelectedRentalBikeId(null)
          setRentalBikeOpenError(null)
        }
      }}
    />
  ) : null

  async function openSelectedRentalBike() {
    const bike = nearbyRentalBikes.find((item) => item.id === selectedRentalBikeId)
    if (!bike) return
    setRentalBikeOpenError(null)
    try {
      await openRentalBike(bike)
    } catch (err) {
      setRentalBikeOpenError(err instanceof Error ? err.message : 'De aanbieder kon niet worden geopend.')
    }
  }

  const ez = useEzPark({
    enabled: ezOn,
    avoidLez: showLez,
    start,
    end,
    canPlan: inputs.hasStart && inputs.hasEnd,
    resolveStart: inputs.resolveStart,
    resolveEnd: inputs.resolveEnd,
    departInMinutes: inputs.departInMinutes,
    hint: inputs.hint,
    onOverlay: setEzOverlay,
    pick: ezPick,
  })

  return (
    <View style={{ flex: 1, backgroundColor: p.bg }} onLayout={(e) => setContainerH(e.nativeEvent.layout.height)}>
      <View style={{ position: 'absolute', top: 0, left: 0, right: 0, bottom: 0 }}>
        <ParkingMap
          height="100%"
          parkings={ezOn ? mapParkings : []}
          bluePins
          showLez={showLez}
          selected={null}
          hoverInfo
          events={weekEvents}
          hotspots={hotspots}
          friends={friendsOnMap}
          onEventPick={pickEvent}
          onUserPosition={onUserPosition}
          focusLocation={focusLocation}
          eventSheetTop={plannerBottom + 8}
          onEzParkPick={(slug) => setEzPick({ slug, n: Date.now() })}
          route={ezOn ? null : routeOverlay}
          rentalBikes={mode === 'bike' && showRentalBikes ? nearbyRentalBikes : undefined}
          transitStops={mode === 'transit' ? transitStops : undefined}
          selectedStopId={selectedStopId}
          onStopSelect={(id) => {
            setSelectedStopId(id)
            // Een gekozen halte klapt het paneel open, zodat de vertrektijden meteen zichtbaar zijn.
            if (id) setStopOpen((n) => n + 1)
          }}
          selectedRentalBikeId={selectedRentalBikeId}
          chargingStations={chargingStations}
          selectedChargingId={chargingSelected}
          onChargingSelect={setChargingSelected}
          onRentalBikeSelect={(id) => {
            setSelectedRentalBikeId(id)
            setRentalBikeOpenError(null)
          }}
          onMapClick={(lat, lon) => setMapClick({ lat, lon, n: Date.now() })}
          ezpark={ezOn ? ezOverlay : (mode === 'transit' && transitOverlay) || markerOverlay}
        />
      </View>

      <View pointerEvents="box-none" style={{ paddingHorizontal: 12, paddingTop: 8 }} onLayout={(e) => setPlannerBottom(e.nativeEvent.layout.y + e.nativeEvent.layout.height)}>
        <Card style={{ marginBottom: 0, padding: 8 }}>{inputs.fields}</Card>
      </View>

      <BottomSheet containerHeight={containerH} minHeight={132} topInset={plannerBottom + 12} expandKey={carOpen + stopOpen}>
        {linkupChat ? (
          <View style={{ gap: 8, padding: 10, borderRadius: Radius.md, borderWidth: 1, borderColor: p.brand, backgroundColor: p.brandSoft }}>
            <Txt variant="strong">{`Linkup voor ${linkupChatName ?? 'deze chat'}`}</Txt>
            <Txt variant="smallMuted">Kies een evenement op de kaart, of een plek via de kaart of een adres bij Bestemming.</Txt>
            <View style={{ flexDirection: 'row', flexWrap: 'wrap', gap: 8 }}>
              <Btn variant="primary" label={end ? `Kies ${end.label}` : 'Kies eerst een plek'} disabled={!end} onPress={confirmLinkup} />
              <Btn label="Annuleren" onPress={() => { router.setParams({ linkupChat: undefined, linkupChatName: undefined }); router.back() }} />
            </View>
          </View>
        ) : end && (
          <View style={{ flexDirection: 'row' }}>
            <LinkupButton place={{ placeName: end.label, lat: end.lat, lon: end.lon, eventId: linkupEventId }} label={`Linkup bij ${end.label}`} />
          </View>
        )}
        <ModePicker value={mode} onChange={selectMode} />
        {inputs.departField}
        {toggles}
        {rentalBikeToggle}
        {mode === 'transit' && !selectedStop && <Txt variant="note">Tik op een halte op de kaart om de volgende vertrekken en vertragingen te zien.</Txt>}
        {mode === 'transit' && selectedStop && <TransitDeparturesPanel stopId={selectedStop.id} stopName={selectedStop.name} onClose={() => setSelectedStopId(null)} />}
        {mode === 'bike' && showRentalBikes && (
          <RentalBikesPanel
            bikes={nearbyRentalBikes}
            selectedBikeId={selectedRentalBikeId}
            loading={rentalBikesLoading}
            error={rentalBikesError}
            openError={rentalBikeOpenError}
            sortLabel={rentalBikeSortLabel}
            rideMinutes={bikeTrip ? bikeTrip.ride.durationMinutes : route?.durationMinutes ?? null}
            onSelect={(id) => {
              setSelectedRentalBikeId(id)
              setRentalBikeOpenError(null)
            }}
            onOpen={() => void openSelectedRentalBike()}
          />
        )}
        {error && !lezBlocked && <Banner style={{ marginBottom: 0 }}>{error}</Banner>}
        {lezBlocked && (
          <Banner style={{ marginBottom: 0 }}>
            Deze route komt in de LEZ. Wil je EZ Park gebruiken: parkeer buiten de zone en ga verder te voet of met het OV?
            {'\n'}
            <Txt style={{ color: p.brand, fontWeight: '700' }} onPress={startEzPark}>Gebruik EZ Park</Txt>
          </Banner>
        )}
        {ezOn && ez.controls}
        <Section title="Route Overview" animate={true}>
          {ezOn ? (
            ez.overview
          ) : (
            <>
              {!route && !transitRoute && !planning ? (
                <View style={{ gap: 12 }}>
                  {[1, 2, 3].map((i) => (
                    <SkeletonCard key={i} />
                  ))}
                </View>
              ) : planning ? (
                <View style={{ gap: 12 }}>
                  {[1, 2].map((i) => (
                    <SkeletonCard key={i} />
                  ))}
                </View>
              ) : (
                <>
                  {/* Route header with key stats */}
                  <DataGrid columns={2} gap={10}>
                    <StatBox
                      label="Distance"
                      value={transitRoute ? transitRoute.distanceKm.toFixed(1) : route ? route.distanceKm.toFixed(1) : '—'}
                      unit={transitRoute || route ? 'km' : undefined}
                      highlight={false}
                      animate={true}
                    />
                    <StatBox
                      label="Duration"
                      value={transitRoute ? Math.round(transitRoute.durationMinutes) : route ? Math.round(route.durationMinutes) : '—'}
                      unit={transitRoute || route ? 'min' : undefined}
                      highlight={true}
                      animate={true}
                    />
                  </DataGrid>

                  {/* Transit legs */}
                  {transitRoute && (
                    <Section title="Transit Legs" animate={true}>
                      <TransitLegsOverview legs={transitRoute.legs} />
                    </Section>
                  )}

                  {/* Car legs */}
                  {carLegs.length > 0 && (
                    <Section title="Car Route" animate={true}>
                      <TransitLegsOverview legs={carLegs} />
                    </Section>
                  )}

                  {/* Fare information */}
                  {transitRoute && transitFareLabel(transitRoute.legs) && (
                    <DetailItem
                      label="Ticket Price"
                      value={<Txt variant="strong">{transitFareLabel(transitRoute.legs)} <Txt variant="smallMuted">(transfers incl.)</Txt></Txt>}
                      highlight={true}
                      animate={true}
                    />
                  )}

                  {/* Rental bike cost */}
                  {mode === 'bike' && showRentalBikes && route && (
                    <DetailItem
                      label="Rental Bike Cost"
                      value={rentalCostLabel(bikeTrip ? bikeTrip.ride.durationMinutes : route.durationMinutes)}
                      animate={true}
                    />
                  )}

                  {/* Route notes */}
                  {!route && !transitRoute && !planning && <Txt variant="note">Select start and destination and press "Calculate Route".</Txt>}
                  {route && <Txt variant="note">{route.routeSummary}</Txt>}
                  {transitRoute && <Txt variant="note">{transitRoute.summary}</Txt>}
                  {route?.lezWarning && <Txt variant="note">{route.lezWarning}</Txt>}

                  {/* Destination parking rates */}
                  {route?.destinationGarage && (
                    <Section title={`Rate: ${route.destinationGarage.name}`} animate={true}>
                      {route.destinationGarage.manualRate
                        ? <ManualRateInfo rate={route.destinationGarage.manualRate} />
                        : <GarageRate rate={route.destinationGarage.rate ?? undefined} />}
                    </Section>
                  )}
                  {route?.destinationParking && <StreetRate info={route.destinationParking} arrival={arriveAt} />}

                  {/* Charging stations for electric vehicles */}
                  {showChargingStations && mode === 'car' && (
                    <Section title="Charging Stations" animate={true}>
                      <ChargingStationsMobile
                        destination={end ? { lat: end.lat, lon: end.lon } : null}
                        selectedId={chargingSelected}
                        onSelect={setChargingSelected}
                        onShownChange={setChargingStations}
                        onRouteTo={(s) => inputs.chooseEnd({ lat: s.lat, lon: s.lon, label: `Laadpaal ${s.street}` })}
                      />
                    </Section>
                  )}
                  {/* Route details: staan altijd onderaan, na tarieven en laadpalen */}
                  <Section title="Details" animate={true}>
                    <DetailItem
                      label="Start Point"
                      value={start?.label ?? '—'}
                      animate={true}
                    />
                    <DetailItem
                      label="Destination"
                      value={end?.label ?? '—'}
                      animate={true}
                    />
                    <DetailItem
                      label="Transport Mode"
                      value={<Badge variant="info">{MODE_LABEL[mode]}</Badge>}
                      animate={true}
                    />
                    <DetailItem
                      label="Departure Time"
                      value={transitRoute ? time(new Date(transitRoute.departureAt)) : route ? time(departAt) : '—'}
                      animate={true}
                    />
                    <DetailItem
                      label="Arrival Time"
                      value={transitRoute ? time(new Date(transitRoute.arrivalAt)) : arriveAt ? time(arriveAt) : '—'}
                      animate={true}
                    />
                  </Section>
                </>
              )}
            </>
          )}
        </Section>
      </BottomSheet>
    </View>
  )
}

/** Vrienden met locatie, alleen als "toon op routekaart" aanstaat; ververst elke 30 seconden. */
function useFriendsOnMap(): Friend[] {
  const [friends, setFriends] = useState<Friend[]>([])

  useEffect(() => {
    let cancelled = false
    let timer: ReturnType<typeof setTimeout> | undefined
    const tick = async () => {
      try {
        const { user } = await api.friends.me()
        if (!user.showFriendsOnMap) {
          if (!cancelled) setFriends([])
        } else {
          const overview = await api.friends.overview()
          if (!cancelled) setFriends(overview.friends.filter((f) => f.lat != null && f.lon != null))
        }
      } catch {
        if (!cancelled) setFriends([])
      }
      if (!cancelled) timer = setTimeout(tick, 30_000)
    }
    void tick()
    return () => {
      cancelled = true
      clearTimeout(timer)
    }
  }, [])

  return friends
}

/** Een plek die op meerdere dagen voorkomt wordt één hotspot: grootste dagtotaal, top als ze ooit top was. */
function mergeHotspots(days: Hotspot[][]): Hotspot[] {
  const byId = new Map<string, Hotspot>()
  for (const h of days.flat()) {
    const prev = byId.get(h.id)
    if (!prev) {
      byId.set(h.id, { ...h })
      continue
    }
    const events = new Map(prev.events.map((e) => [e.id, e]))
    for (const e of h.events) events.set(e.id, e)
    byId.set(h.id, {
      ...prev,
      interest: Math.max(prev.interest, h.interest),
      kind: prev.kind === 'top' || h.kind === 'top' ? 'top' : 'drempel',
      rank: Math.min(prev.rank, h.rank),
      events: [...events.values()],
    })
  }
  return [...byId.values()]
}

/** Hotspots van vandaag en de twee volgende dagen. Zoekt de server nog plaatsen op, dan vragen we later opnieuw. */
function useHotspots(): Hotspot[] {
  const [items, setItems] = useState<Hotspot[]>([])

  useEffect(() => {
    let cancelled = false
    let timer: ReturnType<typeof setTimeout> | undefined
    const day = (n: number) => new Date(Date.now() + n * 864e5).toLocaleDateString('en-CA', { timeZone: 'Europe/Brussels' })
    const load = async (attempt: number) => {
      // Zonder hotspots blijft de kaart gewoon werken.
      const days = await Promise.all([0, 1, 2].map((n) => api.hotspots(day(n)).catch(() => null)))
      if (cancelled) return
      setItems(mergeHotspots(days.map((d) => d?.hotspots ?? [])))
      if (days.some((d) => d && !d.complete) && attempt < 6) timer = setTimeout(() => void load(attempt + 1), 5000)
    }
    void load(0)
    return () => {
      cancelled = true
      clearTimeout(timer)
    }
  }, [])

  return items
}

/** Evenementen van de komende 7 dagen, met coördinaat uit de Vlaamse geolocatie (onthouden in AsyncStorage). */
function useWeekEvents(): MapEvent[] {
  const [items, setItems] = useState<MapEvent[]>([])

  useEffect(() => {
    let cancelled = false
    void (async () => {
      let events: GentEvent[]
      try {
        events = await api.events()
      } catch {
        return
      }
      const now = Date.now()
      const weekAhead = now + 7 * 24 * 3600 * 1000
      const thisWeek = events.filter((e) => {
        if (e.isPast || e.isOnline || !e.place) return false
        if (e.isHappeningNow) return true
        const t = e.startsAtUtc ? new Date(e.startsAtUtc).getTime() : NaN
        return t >= now - 3 * 3600 * 1000 && t <= weekAhead
      })

      const found: MapEvent[] = []
      for (const e of thisWeek) {
        const at = await locatePlace(e.place!)
        if (cancelled) return
        if (at) {
          found.push({ event: e, lat: at.lat, lon: at.lon })
          setItems([...found])
        }
      }
    })()
    return () => { cancelled = true }
  }, [])

  return items
}
