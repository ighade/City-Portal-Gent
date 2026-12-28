import { useEffect, useRef, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import L, {
  addThemedBasemap,
  GENT_BOUNDS,
  GENT_CENTER,
  OSM_ATTRIBUTION,
  OSM_REFERRER_POLICY,
  OSM_TILES,
} from '../leaflet'
import { api } from '../api'
import { drawFriends } from './FriendsMap'
import { RENTAL_BIKE_ICONS } from '../rentalBikes'
import type { RentalBike } from '../rentalBikes'
import type { ChargingStation } from '../chargingStations'
import { busyness, busynessLabel, kindLabel } from '../types'
import type { EzParkLeg, Friend, GentEvent, Hotspot, Parking, TransitStop } from '../types'
import { KINDS, isOpenEnded } from '../roadworks'
import type { Work } from '../roadworks'

interface RoutePoint {
  lat: number
  lon: number
  label: string
}

interface RouteOverlay {
  start: RoutePoint
  end: RoutePoint
  mode: 'car' | 'foot-walking' | 'cycling-regular'
  points: Array<{ lat: number; lon: number }>
  /** Deelfiets: het stuk te voet van de start naar de fiets, gestippeld getekend. */
  walkPoints?: Array<{ lat: number; lon: number }>
}

/** Een evenement met coördinaat, voor de kalenderspelden op de routekaart. */
export interface MapEvent {
  event: GentEvent
  lat: number
  lon: number
}

interface Props {
  parkings: Parking[]
  basemap: 'grb' | 'osm'
  /** Tekent de lage-emissiezone eronder. Achtergrond, geen meting — zie de stijl in app.css. */
  showLez: boolean
  /** Welke parking in de lijst is aangewezen; die speld springt naar voren. */
  selected?: string | null
  onSelect?: (slug: string | null) => void
  route?: RouteOverlay | null
  /** Alle spelden in één blauw, zonder drukte-kleur (routepagina). */
  bluePins?: boolean
  /** Klik op een leeg stuk kaart; voor het kiezen van start of bestemming. */
  onMapClick?: (lat: number, lon: number) => void
  /** EZ Park: start, bestemming en de benen van de gekozen route. */
  ezpark?: EzParkOverlay | null
  /** Info bij hoveren in plaats van een popup bij klikken; klikken meldt alleen de selectie. */
  hoverInfo?: boolean
  /** Klik op een EZ Park-speld. */
  onEzParkPick?: (slug: string) => void
  /** Evenementen als kalenderspeld; hoveren toont de kaart, klikken meldt het evenement. */
  events?: MapEvent[]
  /** Drukke plekken per dag: een gekleurde, pulserende cirkel waarvan de grootte het aantal mensen volgt. */
  hotspots?: Hotspot[]
  /** Vrienden met een gedeelde locatie, getekend met hun profielfoto. */
  friends?: Friend[]
  onEventPick?: (event: MapEvent) => void
  /** Deelfietsen (Dott/Bolt) als logo-speld; de gekozen fiets krijgt een gele ring. */
  rentalBikes?: RentalBike[]
  selectedRentalBikeId?: string | null
  onRentalBikeSelect?: (id: string) => void
  chargingStations?: ChargingStation[]
  selectedChargingId?: string | null
  onChargingSelect?: (id: string) => void
  /** OV-haltes (canvas-bolletjes); de gekozen halte is gemarkeerd. */
  transitStops?: TransitStop[]
  selectedStopId?: string | null
  onStopSelect?: (id: string) => void
  /** Wegenwerken en inname van openbaar domein. */
  works?: Work[]
}

interface EzParkOverlay {
  start?: { lat: number; lon: number } | null
  end?: { lat: number; lon: number } | null
  legs: EzParkLeg[]
  parks?: Array<{ lat: number; lon: number; name: string; slug: string; details: string[]; available: number | null; capacity: number }>
}

/**
 * De kaart met een speld per parking.
 *
 * <b>Op de speld staat het aantal vrije plaatsen</b>, niet alleen een kleur. Dat is de reden om
 * de kaart te openen, en het maakt de kaart leesbaar voor wie kleur slecht onderscheidt: rood en
 * groen verschillen hier ook in wat erin staat. Een parking zonder meting krijgt een open ring
 * met haar capaciteit — zichtbaar anders dan een gemeten plek.
 */
/** Zwarte of witte tekst, afhankelijk van de lijnkleur. */
export function textOn(hex?: string) {
  if (!hex) return '#fff'
  const n = parseInt(hex, 16)
  const lum = (0.299 * ((n >> 16) & 255) + 0.587 * ((n >> 8) & 255) + 0.114 * (n & 255)) / 255
  return lum > 0.6 ? '#111827' : '#fff'
}

/** OV-haltes verschijnen pas vanaf dit zoomniveau. */
const STOP_MIN_ZOOM = 15

export function ParkingMap({ parkings, basemap, showLez, selected, onSelect, route, onMapClick, ezpark, bluePins, hoverInfo, onEzParkPick, events, onEventPick, hotspots, friends, rentalBikes, selectedRentalBikeId, onRentalBikeSelect, chargingStations, selectedChargingId, onChargingSelect, transitStops, selectedStopId, onStopSelect, works }: Props) {
  const host = useRef<HTMLDivElement>(null)
  const map = useRef<L.Map | null>(null)
  const layer = useRef<L.LayerGroup | null>(null)
  const routeLayer = useRef<L.LayerGroup | null>(null)
  const ezLayer = useRef<L.LayerGroup | null>(null)
  const worksLayer = useRef<L.LayerGroup | null>(null)
  const clickHandler = useRef(onMapClick)
  clickHandler.current = onMapClick
  const eventLayer = useRef<L.LayerGroup | null>(null)
  const friendLayer = useRef<L.LayerGroup | null>(null)
  const rentalLayer = useRef<L.LayerGroup | null>(null)
  const stopLayer = useRef<L.LayerGroup | null>(null)
  const stopPick = useRef(onStopSelect)
  stopPick.current = onStopSelect
  const rentalPick = useRef(onRentalBikeSelect)
  rentalPick.current = onRentalBikeSelect
  const chargingLayer = useRef<L.LayerGroup | null>(null)
  const chargingPick = useRef(onChargingSelect)
  chargingPick.current = onChargingSelect
  const eventPick = useRef(onEventPick)
  eventPick.current = onEventPick
  const ezPick = useRef(onEzParkPick)
  ezPick.current = onEzParkPick
  const base = useRef<{ remove(): void; bringToBack(): void } | null>(null)
  const lez = useRef<L.GeoJSON | null>(null)
  const markers = useRef<Map<string, L.Marker>>(new Map())
  const navigate = useNavigate()
  const [zoom, setZoom] = useState(13)
  // De kaart zelf: één keer aanmaken en laten staan. Hem bij elke nieuwe meting opnieuw bouwen
  // zou de bezoeker om de minuut terugzetten naar het beginzicht.
  useEffect(() => {
    if (!host.current || map.current) return
    const m = L.map(host.current, {
      center: GENT_CENTER,
      zoom: 13,
      minZoom: 11,
      maxZoom: 18,
      maxBounds: L.latLngBounds(GENT_BOUNDS),
      maxBoundsViscosity: 0.7,
      zoomControl: true,
      scrollWheelZoom: true,
    })
    layer.current = L.layerGroup().addTo(m)
    map.current = m
    m.on('click', (e: L.LeafletMouseEvent) => clickHandler.current?.(e.latlng.lat, e.latlng.lng))
    m.on('zoomend', () => setZoom(m.getZoom()))

    return () => {
      m.remove()
      map.current = null
      layer.current = null
      base.current = null
      lez.current = null
      markers.current.clear()
    }
  }, [])

  // De achtergrondkaart, apart, want die is verwisselbaar.
  useEffect(() => {
    const m = map.current
    if (!m) return
    base.current?.remove()
    base.current =
      basemap === 'osm'
        ? L.tileLayer(OSM_TILES, {
            attribution: OSM_ATTRIBUTION,
            maxZoom: 19,
            // Caddy zet `Referrer-Policy: no-referrer` op de pagina, en OpenStreetMap weigert
            // naamloze tegelverzoeken. Dit attribuut geldt alleen voor deze plaatjes.
            referrerPolicy: OSM_REFERRER_POLICY,
          }).addTo(m)
        : addThemedBasemap(m)
    base.current.bringToBack()
  }, [basemap])

  // De lage-emissiezone. Ze wordt één keer opgehaald en daarna alleen aan- of uitgezet: het
  // vinkje mag geen nieuwe oproep kosten, en de zone verandert toch niet tussendoor.
  useEffect(() => {
    const m = map.current
    if (!m) return

    if (!showLez) {
      lez.current?.remove()
      return
    }
    if (lez.current) {
      lez.current.addTo(m)
      lez.current.bringToBack()
      base.current?.bringToBack()
      return
    }

    let cancelled = false
    void api
      .lez()
      .then((collection) => {
        if (cancelled || !map.current) return
        if (collection.features.length === 0) return
        lez.current = L.geoJSON(collection as unknown as Parameters<typeof L.geoJSON>[0], {
          // De kleuren staan in app.css, niet hier: een SVG-presentatieattribuut lost `var()`
          // niet op, dus `color: 'var(--lez-line)'` zou stilzwijgend zwart worden. Via een
          // klasse volgt de zone bovendien vanzelf het lichte of donkere thema.
          style: { className: 'lez-shape', interactive: false },
        })
        lez.current.addTo(map.current)
        lez.current.bringToBack()
        base.current?.bringToBack()
      })
      .catch(() => {
        // Een ontbrekende achtergrondlaag is geen reden om de kaart te laten struikelen.
      })

    return () => {
      cancelled = true
    }
  }, [showLez])

  // Route-overlay: één lijn en twee markers. Dit is voor de routepagina en hoeft de kaart van de
  // parkinglijst niet te veranderen.
  useEffect(() => {
    const m = map.current
    if (!m) return

    routeLayer.current?.remove()
    routeLayer.current = null
    if (!route) return

    const group = L.layerGroup().addTo(m)
    const polyline = L.polyline(
      route.points.map((p) => [p.lat, p.lon] as [number, number]),
      route.mode === 'foot-walking' ? { color: '#475569', weight: 4, opacity: 0.9, dashArray: '2 8' }
        : route.mode === 'cycling-regular' ? { color: '#16a34a', weight: 5, opacity: 0.9 }
        : { color: '#d94a4a', weight: 5, opacity: 0.9 },
    )
    polyline.addTo(group)
    if (route.walkPoints && route.walkPoints.length > 0) {
      L.polyline(
        route.walkPoints.map((p) => [p.lat, p.lon] as [number, number]),
        { color: '#475569', weight: 4, opacity: 0.9, dashArray: '2 8' },
      ).addTo(group)
    }

    routeLayer.current = group
    const bounds = L.latLngBounds([
      [route.start.lat, route.start.lon],
      [route.end.lat, route.end.lon],
      ...route.points.map((p) => [p.lat, p.lon] as [number, number]),
      ...(route.walkPoints ?? []).map((p) => [p.lat, p.lon] as [number, number]),
    ])
    m.fitBounds(bounds.pad(0.18), { animate: true })
  }, [route])

  // EZ Park: gekozen start/bestemming plus de benen van de geselecteerde optie.
  useEffect(() => {
    const m = map.current
    if (!m) return

    ezLayer.current?.remove()
    ezLayer.current = null
    if (!ezpark) return

    const group = L.layerGroup().addTo(m)
    const bounds: Array<[number, number]> = []
    const dot = (p: { lat: number; lon: number }, color: string, label: string) => {
      L.circleMarker([p.lat, p.lon], { radius: 9, color: '#fff', weight: 3, fillColor: color, fillOpacity: 1 })
        .bindTooltip(label, { permanent: true, direction: 'top', offset: [0, -8] })
        .addTo(group)
      bounds.push([p.lat, p.lon])
    }
    if (ezpark.start) dot(ezpark.start, '#2563eb', 'Start')
    if (ezpark.end) dot(ezpark.end, '#c2410c', 'Bestemming')

    for (const park of ezpark.parks ?? []) {
      const pin = L.marker([park.lat, park.lon], {
        title: park.name,
        zIndexOffset: 1000,
        icon: L.divIcon({
          className: '',
          html: '<span style="display:flex;align-items:center;justify-content:center;width:34px;height:34px;border-radius:50%;background:#3b82f6;color:#fff;border:3px solid #fff;box-shadow:0 1px 4px rgba(0,0,0,.4);font:700 18px/1 sans-serif">P</span>',
          iconSize: [34, 34],
          iconAnchor: [17, 17],
        }),
      })
        .bindPopup(
          `<div class="pin-popup"><strong>${escape(park.name)}</strong>${park.available != null && park.capacity > 0 ? occupancyBar(park.available, park.capacity) : '<p>Beschikbaarheid onbekend</p>'}${park.details.map((d) => `<p>${escape(d)}</p>`).join('')}${infoLink(park.slug)}</div>`,
          { closeButton: false, maxWidth: 260, autoPan: false, offset: [0, -8] },
        )
        .on('click', (e) => {
          L.DomEvent.stopPropagation(e)
          ezPick.current?.(park.slug)
        })
        .addTo(group)
      hoverPopup(pin)
      bounds.push([park.lat, park.lon])
    }

    for (const leg of ezpark.legs) {
      if (leg.coordinates.length < 2) continue
      const points = leg.coordinates.map(([lat, lon]) => [lat, lon] as [number, number])
      const transitColor = leg.color ? `#${leg.color}` : leg.mode === 'tram' ? '#d97706' : '#0f766e'
      const style =
        leg.mode === 'drive' ? { color: '#d94a4a', weight: 5 }
        : leg.mode === 'walk' ? { color: '#475569', weight: 4, dashArray: '2 8' }
        : { color: transitColor, weight: 6 }
      L.polyline(points, { ...style, opacity: 0.9 }).addTo(group)
      if ((leg.mode === 'bus' || leg.mode === 'tram') && leg.line) {
        const mid = points[Math.floor(points.length / 2)]
        L.marker(mid, {
          interactive: false,
          icon: L.divIcon({
            className: '',
            html: `<span class="line-badge" style="background:${transitColor};color:${textOn(leg.color)}">${leg.line}</span>`,
            iconSize: [0, 0],
          }),
        }).addTo(group)
      }
      bounds.push(...points)
    }

    ezLayer.current = group
    if (ezpark.legs.length > 0 && bounds.length > 0) m.fitBounds(L.latLngBounds(bounds).pad(0.15), { animate: true })
  }, [ezpark])

  // Evenementen van deze week: kalenderspeld, kaart bij hoveren, route bij klikken.
  useEffect(() => {
    const m = map.current
    if (!m) return
    if (!events || events.length === 0) return

    const draw = () => {
    eventLayer.current?.remove()
    const group = L.layerGroup().addTo(m)

    // Spelden die op het scherm dichter dan EVENT_CLUSTER_PX bij elkaar liggen worden één speld;
    // bij inzoomen vallen ze vanzelf uit elkaar.
    const clusters: Array<{ items: MapEvent[]; x: number; y: number }> = []
    for (const item of events) {
      const pt = m.project([item.lat, item.lon])
      const near = clusters.find((c) => Math.hypot(c.x - pt.x, c.y - pt.y) < EVENT_CLUSTER_PX)
      if (near) near.items.push(item)
      else clusters.push({ items: [item], x: pt.x, y: pt.y })
    }

    for (const { items } of clusters) {
      const first = items[0]
      const lat = items.reduce((sum, i) => sum + i.lat, 0) / items.length
      const lon = items.reduce((sum, i) => sum + i.lon, 0) / items.length
      let closeTimer: number | undefined
      L.marker([lat, lon], {
        title: items.length > 1 ? `${items.length} evenementen` : first.event.name,
        zIndexOffset: 500,
        icon: L.divIcon({
          className: '',
          html: `<span class="event-pin" title="${escape(first.event.name)}">${calendarSvg}${items.length > 1 ? `<span class="event-pin-count">${items.length}</span>` : ''}</span>`,
          iconSize: [30, 30],
          iconAnchor: [15, 15],
          popupAnchor: [0, -14],
        }),
      })
        .bindPopup(eventGroupHtml(items), {
          closeButton: false,
          maxWidth: 800,
          minWidth: 260,
          autoPan: false,
          className: 'event-popup event-popup-group',
        })
        .on('mouseover', (e) => {
          const marker = e.target as L.Marker
          const popup = marker.getPopup()
          if (!popup) return
          window.clearTimeout(closeTimer)
          popup.options.offset = L.point(0, 0)
          // De kaart past in de ruimte boven of onder de speld, de grootste van de twee; wat niet past scrolt.
          const y = m.latLngToContainerPoint(marker.getLatLng()).y
          const roomAbove = y - 34 - 8
          const roomBelow = m.getSize().y - y - 56 - 8
          popup.options.maxHeight = Math.max(160, Math.max(roomAbove, roomBelow))
          marker.openPopup()
          const height = popup.getElement()?.offsetHeight ?? 0
          const below = height > roomAbove && roomBelow > roomAbove
          popup.getElement()?.classList.toggle('event-popup-below', below)
          if (below) {
            // Kaart helemaal onder de speld: boven de wrapper zit 20 px marge, de speld is 30 px hoog.
            popup.options.offset = L.point(0, height + 56)
            popup.update()
          }
          const el = popup.getElement()
          if (el && !el.dataset.bound) {
            // De kaart blijft open zolang de muis erboven staat, om te scrollen en een kaart aan te klikken.
            el.dataset.bound = '1'
            el.addEventListener('mouseenter', () => window.clearTimeout(closeTimer))
            el.addEventListener('mouseleave', () => { closeTimer = window.setTimeout(() => marker.closePopup(), 150) })
            el.addEventListener('click', (ev) => {
              const card = (ev.target as HTMLElement).closest<HTMLElement>('[data-event-index]')
              const picked = card ? items[Number(card.dataset.eventIndex)] : undefined
              if (!picked) return
              marker.closePopup()
              navigate(`/events/${encodeURIComponent(picked.event.id)}`)
            })
          }
        })
        .on('mouseout', (e) => {
          const marker = e.target as L.Marker
          closeTimer = window.setTimeout(() => marker.closePopup(), 250)
        })
        .on('click', (e) => {
          L.DomEvent.stopPropagation(e)
          eventPick.current?.(first)
        })
        .addTo(group)
    }
    eventLayer.current = group
    }

    draw()
    m.on('zoomend', draw)
    return () => {
      m.off('zoomend', draw)
      eventLayer.current?.remove()
      eventLayer.current = null
    }
  }, [events])

  // Hotspots: onder de evenementspelden, zodat die klikbaar blijven.
  useEffect(() => {
    const m = map.current
    if (!m || !hotspots?.length) return
    const group = L.layerGroup().addTo(m)
    for (const h of hotspots) {
      const size = hotspotSize(h.interest)
      L.marker([h.lat, h.lon], {
        zIndexOffset: -1000,
        interactive: false,
        icon: L.divIcon({
          className: '',
          html: `<span class="hotspot hotspot-${h.kind}" style="width:${size}px;height:${size}px"></span>`,
          iconSize: [size, size],
          iconAnchor: [size / 2, size / 2],
        }),
      }).addTo(group)
    }
    return () => { group.remove() }
  }, [hotspots])

  // Vrienden met profielfoto; offline vrienden tonen hoe lang geleden hun locatie was.
  useEffect(() => {
    const m = map.current
    if (!m) return
    friendLayer.current?.remove()
    friendLayer.current = null
    if (!friends || friends.length === 0) return
    const group = L.layerGroup().addTo(m)
    drawFriends(group, friends)
    friendLayer.current = group
    return () => {
      friendLayer.current?.remove()
      friendLayer.current = null
    }
  }, [friends])

  // OV-haltes: ~2000 bolletjes op één canvas, zodat de kaart vlot blijft.
  useEffect(() => {
    const m = map.current
    if (!m) return
    stopLayer.current?.remove()
    stopLayer.current = null
    if (!transitStops || transitStops.length === 0 || zoom < STOP_MIN_ZOOM) return
    const renderer = L.canvas({ padding: 0.5 })
    const group = L.layerGroup().addTo(m)
    for (const s of transitStops) {
      const sel = s.id === selectedStopId
      L.circleMarker([s.lat, s.lon], {
        renderer,
        radius: sel ? 9 : 5,
        weight: sel ? 3 : 1.5,
        color: sel ? '#b45309' : '#1d4ed8',
        fillColor: sel ? '#fbbf24' : '#ffffff',
        fillOpacity: 1,
      })
        .bindTooltip(s.name)
        .on('click', (e) => {
          L.DomEvent.stopPropagation(e)
          stopPick.current?.(s.id)
        })
        .addTo(group)
    }
    stopLayer.current = group
    return () => {
      stopLayer.current?.remove()
      stopLayer.current = null
    }
  }, [transitStops, selectedStopId, zoom])

  // Deelfietsen: logo per aanbieder, geselecteerde fiets met gele ring.
  useEffect(() => {
    const m = map.current
    if (!m) return
    rentalLayer.current?.remove()
    rentalLayer.current = null
    if (!rentalBikes || rentalBikes.length === 0) return
    const group = L.layerGroup().addTo(m)
    for (const bike of rentalBikes) {
      const sel = bike.id === selectedRentalBikeId
      const icon = L.divIcon({
        className: '',
        html: `<img class="rental-pin${sel ? ' rental-pin-sel' : ''}" src="${RENTAL_BIKE_ICONS[bike.provider]}" alt="${bike.provider}" />`,
        iconSize: [34, 34],
        iconAnchor: [17, 17],
      })
      L.marker([bike.lat, bike.lon], { icon, zIndexOffset: sel ? 1000 : 0, title: `${bike.provider}-deelfiets` })
        .on('click', (e) => {
          L.DomEvent.stopPropagation(e)
          rentalPick.current?.(bike.id)
        })
        .addTo(group)
    }
    rentalLayer.current = group
    return () => {
      rentalLayer.current?.remove()
      rentalLayer.current = null
    }
  }, [rentalBikes, selectedRentalBikeId])

  useEffect(() => {
    const bike = rentalBikes?.find((b) => b.id === selectedRentalBikeId)
    if (bike) map.current?.panTo([bike.lat, bike.lon])
    // Alleen bij een andere selectie inzoomen/pannen, niet bij elke nieuwe lijst.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selectedRentalBikeId])

  // Laadpalen: bliksemicoon, geselecteerde paal groter en met gele ring.
  useEffect(() => {
    const m = map.current
    if (!m) return
    chargingLayer.current?.remove()
    chargingLayer.current = null
    if (!chargingStations || chargingStations.length === 0) return
    const group = L.layerGroup().addTo(m)
    for (const s of chargingStations) {
      const sel = s.id === selectedChargingId
      const icon = L.divIcon({
        className: '',
        html: `<div class="charging-pin${sel ? ' charging-pin-sel' : ''}"><svg viewBox="0 0 24 24" width="18" height="18" fill="currentColor" aria-hidden="true"><path d="M13 2 4 14h6l-1 8 9-12h-6z"/></svg></div>`,
        iconSize: [34, 34],
        iconAnchor: [17, 17],
      })
      L.marker([s.lat, s.lon], { icon, zIndexOffset: sel ? 1000 : 0, title: `Laadpaal ${s.street}` })
        .on('click', (e) => {
          L.DomEvent.stopPropagation(e)
          chargingPick.current?.(s.id)
        })
        .addTo(group)
    }
    chargingLayer.current = group
    return () => {
      chargingLayer.current?.remove()
      chargingLayer.current = null
    }
  }, [chargingStations, selectedChargingId])

  useEffect(() => {
    const s = chargingStations?.find((c) => c.id === selectedChargingId)
    if (s) map.current?.panTo([s.lat, s.lon])
    // Alleen bij een andere selectie pannen, niet bij elke nieuwe lijst.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selectedChargingId])

  // De spelden: bij elke vernieuwing opnieuw tekenen. Vijftig spelden is niets.
  useEffect(() => {
    const m = map.current
    const group = layer.current
    if (!m || !group) return

    group.clearLayers()
    markers.current.clear()

    // De personeelsstalling van het Stadskantoor deelt haar coördinaat met de openbare — dat is
    // hetzelfde gebouw, en er is met opzet geen kunstmatige verschuiving bij gezet. Teken daarom
    // eerst wat niet openbaar is, zodat de speld waar je wél terechtkunt bovenop ligt.
    for (const p of [...parkings].sort((a, b) => Number(a.isPublic) - Number(b.isPublic))) {
      const marker = L.marker([p.lat, p.lon], {
        icon: icon(p, bluePins),
        title: p.name,
        riseOnHover: true,
        keyboard: true,
        alt: `${p.name}, ${describe(p)}`,
      })
      if (hoverInfo) {
        marker.bindPopup(popup(p, false), { closeButton: false, maxWidth: 260, autoPan: false })
        hoverPopup(marker)
      } else {
        marker.bindPopup(popup(p), { closeButton: true, maxWidth: 260 })
      }
      marker.on('click', (e) => {
        if (hoverInfo) L.DomEvent.stopPropagation(e)
        onSelect?.(p.slug)
      })
      marker.on('popupopen', () => {
        const link = document.getElementById(`popup-link-${p.slug}`)
        link?.addEventListener('click', (e) => {
          e.preventDefault()
          navigate(`/parking/${p.slug}`)
        })
      })
      marker.addTo(group)
      markers.current.set(p.slug, marker)
    }
  }, [parkings, navigate, onSelect, bluePins, hoverInfo])

  // Wat in de lijst aangewezen wordt, opent op de kaart.
  useEffect(() => {
    if (!selected || hoverInfo) return
    const marker = markers.current.get(selected)
    if (!marker || !map.current) return
    map.current.panTo(marker.getLatLng(), { animate: true })
    marker.openPopup()
  }, [selected, parkings])

  // Wegenwerken: polygonen en iconen.
  useEffect(() => {
    const m = map.current
    if (!m) return
    worksLayer.current?.remove()
    worksLayer.current = null
    if (!works || works.length === 0) return

    const group = L.layerGroup().addTo(m)
    const esc = (s: string) => s.replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' })[c]!)
    const fmt = (d: Date | null) => (d ? d.toLocaleDateString('nl-BE', { day: 'numeric', month: 'short', year: 'numeric' }) : '—')
    const ICONS: Partial<Record<string, string>> = { afgesloten: '⛔', parkeer: 'P', beperkt: '🚶' }

    const polygonStyle = (w: Work): L.PathOptions => {
      const color = KINDS[w.kind].color
      switch (w.kind) {
        case 'afgesloten':
          return { color, weight: 3, dashArray: '6 4', fillColor: color, fillOpacity: 0.45 }
        case 'parkeer':
          return { color, weight: 2, fillColor: color, fillOpacity: 0.4 }
        case 'beperkt':
          return { color, weight: 2, dashArray: '2 4', fillColor: color, fillOpacity: 0.3 }
        case 'werf':
          return { color: '#2b2640', weight: 2, fillColor: color, fillOpacity: 0.7 }
        default:
          return { color, weight: 1, fillColor: color, fillOpacity: 0.25 }
      }
    }

    const popupHtml = (w: Work): string => {
      const k = KINDS[w.kind]
      const when = isOpenEnded(w.end) ? `Sinds ${fmt(w.start)} · geen einddatum` : `${fmt(w.start)} → ${fmt(w.end)}`
      return `<div class="werk-popup">
        <strong style="color:${k.color}">${esc(k.label)}</strong>${w.severe ? ' <span class="werk-severe">ernstige hinder</span>' : ''}
        ${w.description ? `<p>${esc(w.description.slice(0, 220))}</p>` : ''}
        ${w.consequences.length ? `<ul>${w.consequences.map((c) => `<li>${esc(c)}</li>`).join('')}</ul>` : ''}
        <small>${esc(when)}<br>${esc(w.owner)}</small>
      </div>`
    }

    const sorted = [...works].sort((a, b) => KINDS[b.kind].order - KINDS[a.kind].order)
    for (const w of sorted) {
      L.geoJSON((w as any).geometry, { style: () => polygonStyle(w) }).bindPopup(popupHtml(w), { maxWidth: 280 }).addTo(group)
      const icon = ICONS[w.kind]
      if (icon) {
        L.marker((w as any).center, {
          title: KINDS[w.kind].label,
          zIndexOffset: 500,
          icon: L.divIcon({
            className: '',
            html: `<span class="werk-pin" style="background:${KINDS[w.kind].color}">${icon}</span>`,
            iconSize: [26, 26],
            iconAnchor: [13, 13],
            popupAnchor: [0, -12],
          }),
        })
          .bindPopup(popupHtml(w), { maxWidth: 280 })
          .addTo(group)
      }
    }
    worksLayer.current = group
  }, [works])

  return <div ref={host} className="map" role="application" aria-label="Kaart van de parkings in Gent" />
}

const EVENT_CLUSTER_PX = 34

const calendarSvg =
  '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="3" y="5" width="18" height="16" rx="2"/><path d="M3 10h18M8 3v4M16 3v4"/></svg>'

const eventDate = new Intl.DateTimeFormat('nl-BE', { timeZone: 'Europe/Brussels', day: 'numeric', month: 'short' })
const eventWeekday = new Intl.DateTimeFormat('nl-BE', { timeZone: 'Europe/Brussels', weekday: 'long' })
const eventTime = new Intl.DateTimeFormat('nl-BE', { timeZone: 'Europe/Brussels', hour: '2-digit', minute: '2-digit' })

// Zelfde opbouw en klassen als EventCard op de evenementenpagina.
function eventCardHtml(e: GentEvent, index?: number): string {
  const start = e.startsAtUtc ? new Date(e.startsAtUtc) : null
  const [day, month] = start ? eventDate.format(start).split(' ') : ['', '']
  const cover = e.coverImageUrl
    ? `<img src="${escape(e.coverImageUrl)}" alt="${escape(e.coverCaption ?? e.name)}" referrerpolicy="no-referrer" />`
    : `<div class="event-cover-fallback" aria-hidden="true">${escape(e.name.slice(0, 1).toUpperCase())}</div>`
  return `<div class="card event-card"${index === undefined ? '' : ` data-event-index="${index}"`}>
    <div class="event-cover">${cover}
      ${start ? `<div class="event-date"><b>${escape(day)}</b><span>${escape((month ?? '').replace('.', ''))}</span></div>` : ''}
      ${e.isHappeningNow ? '<span class="event-live">Nu bezig</span>' : ''}
    </div>
    <div class="event-body">
      <h3>${escape(e.name)}</h3>
      ${start ? `<p class="event-when">${escape(eventWeekday.format(start))} · ${escape(eventTime.format(start))}</p>` : ''}
      ${e.place ? `<p class="event-place">${escape(e.place)}</p>` : ''}
      <div class="event-foot">${e.socialSummary ? `<span>${escape(e.socialSummary)}</span>` : ''}${e.ticketPriceLabel ? `<span class="event-price">${escape(e.ticketPriceLabel)}</span>` : ''}</div>
      <p class="event-hint">Klik op de kaart voor details · klik op de speld voor de route</p>
    </div>
  </div>`
}

function eventGroupHtml(items: MapEvent[]): string {
  return `<div class="event-group${items.length === 1 ? ' event-group-single' : ''}">${items.map((item, i) => eventCardHtml(item.event, i)).join('')}</div>`
}

function icon(p: Parking, blue = false): L.DivIcon {
  // Op de routepagina is het een blauwe P-speld; de vrije plaatsen staan in de popup bij hover.
  if (blue) {
    return L.divIcon({
      className: '',
      html: `<span title="${escape(p.name)}" style="display:flex;align-items:center;justify-content:center;width:30px;height:30px;border-radius:50%;background:#3b82f6;color:#fff;border:3px solid #fff;box-shadow:0 1px 4px rgba(0,0,0,.4);font:700 16px/1 sans-serif">P</span>`,
      iconSize: [30, 30],
      iconAnchor: [15, 15],
      popupAnchor: [0, -14],
    })
  }

  const level = busyness(p.status)
  const open = p.status?.isOpen !== false
  const blueStyle = blue ? ' style="background:#3b82f6;border-color:#3b82f6;color:#fff"' : ''

  // Een fietsenstalling krijgt een vierkante speld in plaats van een ronde. Zo is de soort af te
  // lezen zonder op de kleur te steunen — die draagt hier al de drukte.
  if (p.kind === 'bicycle' && p.status) {
    const shape = p.isPublic ? 'pin-bike' : 'pin-bike pin-bike-private'
    return L.divIcon({
      className: '',
      html: `<span class="pin ${shape} level-${level}" title="${escape(p.name)}">${compact(p.status.available)}</span>`,
      iconSize: [36, 36],
      iconAnchor: [18, 18],
      popupAnchor: [0, -17],
    })
  }

  if (!p.hasLiveData || !p.status) {
    // Geen meting: een open ring met de capaciteit. Onmiskenbaar iets anders dan een gemeten plek.
    return L.divIcon({
      className: '',
      html: `<span class="pin pin-unknown"${blueStyle} title="${escape(p.name)}">${compact(p.capacity)}</span>`,
      iconSize: [34, 34],
      iconAnchor: [17, 17],
      popupAnchor: [0, -16],
    })
  }

  const text = open ? compact(p.status.available) : '—'
  return L.divIcon({
    className: '',
    html: `<span class="pin level-${level}"${blueStyle} title="${escape(p.name)}">${text}</span>`,
    iconSize: [38, 38],
    iconAnchor: [19, 19],
    popupAnchor: [0, -18],
  })
}

function compact(n: number | null): string {
  if (n === null) return '—'
  if (n >= 1000) return `${(n / 1000).toFixed(1).replace('.', ',')}k`
  return String(n)
}

function describe(p: Parking): string {
  if (!p.status) return `geen meting, ${p.capacity} plaatsen`
  const available = p.status.available === null
    ? `vrije plaatsen onbekend van ${p.status.capacity}`
    : `${p.status.available} vrij van ${p.status.capacity}`
  if (!p.isPublic) return `privaat, ${available}`
  if (!p.status.isOpen) return 'gesloten'
  return `${busynessLabel[busyness(p.status)]}, ${available}`
}

function popup(p: Parking, withLink = true): string {
  const kind = kindLabel[p.kind] + (p.isPublic ? '' : ' · privaat, voor personeel')
  const available = p.status?.available == null
    ? p.status ? `<b>Onbekend</b> vrij van ${p.status.capacity.toLocaleString('nl-BE')}` : ''
    : p.status
      ? `<b>${p.status.available.toLocaleString('nl-BE')}</b> vrij van ${p.status.capacity.toLocaleString('nl-BE')}`
      : ''
  const occupancy = p.status?.occupancy == null ? '' : ` · ${p.status.occupancy} % bezet`
  const status = p.status
    ? p.status.isOpen
      ? available + occupancy
      : '<b>Gesloten</b>'
    : `${p.capacity.toLocaleString('nl-BE')} plaatsen · de stad meet hier niet`
  const bar = !withLink && p.status?.isOpen && p.status.available != null && p.status.capacity > 0
    ? occupancyBar(p.status.available, p.status.capacity)
    : ''
  return `
    <div class="pin-popup">
      <strong>${escape(p.name)}</strong>
      <small>${kind}${p.address ? ` · ${escape(p.address)}` : ''}</small>
      ${bar || `<p>${status}</p>`}
      ${withLink ? `<a id="popup-link-${escape(p.slug)}" href="/parking/${escape(p.slug)}">Verloop en drukte →</a>` : infoLink(p.slug)}
    </div>`
}

/** Opent in een nieuw tabblad, zodat de route die je aan het plannen bent niet verloren gaat. */
function infoLink(slug: string): string {
  return `<a class="pin-popup-link" href="/parking/${encodeURIComponent(slug)}" target="_blank" rel="noopener">Parkinginfo bekijken ↗</a>`
}

/** Info bij hoveren die open blijft zolang de muis op de speld of op de popup zelf staat, zodat de link aanklikbaar is. */
function hoverPopup(marker: L.Marker) {
  let timer: number | undefined
  const cancel = () => window.clearTimeout(timer)
  const later = () => {
    cancel()
    timer = window.setTimeout(() => marker.closePopup(), 250)
  }
  marker.on('mouseover', () => {
    cancel()
    marker.openPopup()
  })
  marker.on('mouseout', later)
  marker.on('popupopen', () => {
    const el = marker.getPopup()?.getElement()
    el?.addEventListener('mouseenter', cancel)
    el?.addEventListener('mouseleave', later)
  })
}

function occupancyBar(available: number, capacity: number): string {
  const pct = Math.min(100, Math.max(0, Math.round(((capacity - available) / capacity) * 100)))
  const color = pct < 50 ? '#16a34a' : pct < 80 ? '#f59e0b' : '#dc2626'
  return `<div style="display:flex;align-items:center;gap:8px;margin-top:6px">
    <div title="${pct} % bezet" style="width:120px;height:8px;border-radius:999px;background:#e5e7eb;overflow:hidden">
      <div style="width:${Math.max(2, pct)}%;height:100%;background:${color}"></div>
    </div>
    <span style="white-space:nowrap">${available.toLocaleString('nl-BE')} vrij van ${capacity.toLocaleString('nl-BE')}</span>
  </div>`
}

/** Diameter van de cirkel in pixels: de oppervlakte volgt ongeveer het aantal mensen, tussen 44 en 140 px. */
function hotspotSize(interest: number): number {
  return Math.round(Math.min(140, Math.max(44, 20 + Math.sqrt(interest) * 5)))
}

function escape(s: string): string {
  return s.replace(/[&<>"']/g, (c) =>
    c === '&' ? '&amp;' : c === '<' ? '&lt;' : c === '>' ? '&gt;' : c === '"' ? '&quot;' : '&#39;',
  )
}
