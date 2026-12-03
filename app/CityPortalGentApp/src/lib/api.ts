import AsyncStorage from '@react-native-async-storage/async-storage'

import type { ChatConversation, EzParkRequest, FriendMe, FriendSessionInfo, FriendsOverview, GentEvent, GentEventDetail, HotspotsResponse, EzParkResult, GeoJsonCollection, Linkup, LinkupTravelBody, Meta, Parking, Point, RoutePlanRequest, RoutePlanResult, Stats, TransitRouteRequest, TransitDeparturesResult, TransitRouteResult, TransitStop, Trend } from './types'

export class ApiError extends Error {
  constructor(public status: number, message: string, public code?: string) {
    super(message)
  }
}

/** Basis-URL van de backend, uit .env (EXPO_PUBLIC_API_URL). Zonder slash op het einde. */
export const API_URL = (process.env.EXPO_PUBLIC_API_URL ?? '').replace(/\/+$/, '')

/** Maakt van een relatief pad (lokaal bewaarde afbeelding) een volledige URL. */
export const assetUrl = (u: string) => (u.startsWith('/') ? `${API_URL}${u}` : u)

const COOKIE_KEY = 'parkinggent.cookie'

// De sessie is een cookie. React Native bewaart die normaal zelf (credentials: 'include'); lukt dat
// niet, dan nemen we de Set-Cookie-kop over zodra die leesbaar is en sturen hem zelf mee.
let sessionCookie: string | null = null
let unauthorized: (() => void) | null = null

/** Wordt aangeroepen als een oproep 401 geeft: de bezoeker is niet (meer) aangemeld. */
export function setUnauthorizedHandler(handler: (() => void) | null) {
  unauthorized = handler
}

export async function loadSessionCookie() {
  try {
    sessionCookie = await AsyncStorage.getItem(COOKIE_KEY)
  } catch {
    sessionCookie = null
  }
}

export async function clearSessionCookie() {
  sessionCookie = null
  try {
    await AsyncStorage.removeItem(COOKIE_KEY)
  } catch {
    // niets te wissen
  }
}

function captureCookie(res: Response) {
  const raw = res.headers.get('set-cookie')
  if (!raw) return
  // Meerdere cookies kunnen met een komma aaneengeplakt zijn; een komma in "Expires=..." telt niet.
  const pairs = raw
    .split(/,(?=\s*[^;,=\s]+=)/)
    .map((c) => c.split(';')[0].trim())
    .filter((c) => c.includes('='))
  if (pairs.length === 0) return
  const merged = new Map<string, string>()
  for (const c of (sessionCookie ?? '').split(';').map((x) => x.trim()).filter(Boolean)) merged.set(c.split('=')[0], c)
  for (const c of pairs) {
    const [name, value] = [c.split('=')[0], c.slice(c.indexOf('=') + 1)]
    if (value === '') merged.delete(name)
    else merged.set(name, c)
  }
  sessionCookie = merged.size > 0 ? [...merged.values()].join('; ') : null
  void (sessionCookie ? AsyncStorage.setItem(COOKIE_KEY, sessionCookie) : AsyncStorage.removeItem(COOKIE_KEY)).catch(() => undefined)
}

const GEO = 'https://geo.api.vlaanderen.be/geolocation/v4'

// De server zet "nu bezig" bij het importeren vast; een evenement dat al langer dan twee dagen
// begonnen is, is voorbij (er is geen eindtijd bekend).
const STALE_AFTER_MS = 48 * 3600 * 1000

function withLiveState<T extends { startsAtUtc?: string | null; isPast: boolean; isHappeningNow: boolean }>(e: T): T {
  if (!e.startsAtUtc || Date.now() - new Date(e.startsAtUtc).getTime() <= STALE_AFTER_MS) return e
  return { ...e, isPast: true, isHappeningNow: false }
}

interface Place { lat: number; lon: number; label: string }

const inGent = (label: string) => /\bgent\b/i.test(label)

// Eerst via onze eigen server (bereikbaar op het toestel), pas daarna rechtstreeks.
async function geoFetch(kind: 'Location' | 'Suggestion', q: string): Promise<Response> {
  const path = kind === 'Location' ? 'locate' : 'suggest'
  try {
    const viaServer = await fetch(`${API_URL}/api/geo/${path}?q=${encodeURIComponent(q)}`)
    if (viaServer.ok) return viaServer
  } catch {
    // De server is onbereikbaar; probeer rechtstreeks.
  }
  return fetch(`${GEO}/${kind}?c=${kind === 'Location' ? 5 : 10}&q=${encodeURIComponent(q)}`)
}

async function flemishGeocode(q: string): Promise<Place> {
  let res: Response
  try {
    res = await geoFetch('Location', q)
  } catch {
    throw new Error('Geen internetverbinding: adres kan niet opgezocht worden. Controleer de verbinding van je toestel of emulator.')
  }
  const body = res.ok
    ? await res.json() as { LocationResult?: { FormattedAddress?: string; Municipality?: string; Location: { Lat_WGS84: number; Lon_WGS84: number } }[] }
    : {}
  const hits = body.LocationResult ?? []
  const hit = hits.find((h) => h.Municipality?.toLowerCase() === 'gent') ?? hits[0]
  if (!hit) throw new Error('Dit adres werd niet gevonden.')
  return { lat: hit.Location.Lat_WGS84, lon: hit.Location.Lon_WGS84, label: hit.FormattedAddress ?? q }
}

// Plaatsen zonder adres ("Kuipke", "Bijloke") kent de Vlaamse geolocatie niet; OpenStreetMap wel,
// beperkt tot de omgeving van Gent.
// Eerst via onze server: Nominatim weigert de standaard User-Agent van de app, dus rechtstreeks
// vanaf het toestel lukt het vaak niet.
async function placeByName(name: string): Promise<Place> {
  try {
    const viaServer = await fetch(`${API_URL}/api/geo/place?q=${encodeURIComponent(name)}`)
    if (viaServer.ok) return await viaServer.json() as Place
    if (viaServer.status === 404) throw new Error('Deze plaats werd niet gevonden.')
  } catch (e) {
    if (e instanceof Error && e.message === 'Deze plaats werd niet gevonden.') throw e
    // De server is onbereikbaar; probeer rechtstreeks.
  }
  const res = await fetch(
    `https://nominatim.openstreetmap.org/search?format=jsonv2&limit=1&bounded=1&viewbox=3.55,51.15,3.9,50.96&q=${encodeURIComponent(name)}`,
    { headers: { Accept: 'application/json' } },
  )
  const hits = res.ok ? await res.json() as { lat: string; lon: string; display_name: string }[] : []
  if (hits[0]) return { lat: Number(hits[0].lat), lon: Number(hits[0].lon), label: hits[0].display_name }
  return photonByName(name)
}

const squash = (v: string) => v.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().replace(/[^a-z0-9]/g, '')

// Laatste redmiddel: Photon kent ook zaken die onder een samengeschreven naam of zonder soortwoord
// in OpenStreetMap staan ("deVierdeZaal, Driebeekstraat 4"). Alleen treffers waarvan de naam
// echt op de gezochte lijkt tellen; anders krijg je een straat of een stad met dezelfde klank.
async function photonByName(name: string): Promise<Place> {
  const res = await fetch(
    `https://photon.komoot.io/api/?limit=5&lat=51.05&lon=3.72&bbox=3.55,50.96,3.9,51.15&q=${encodeURIComponent(name)}`,
  )
  const body = res.ok
    ? await res.json() as { features?: { geometry: { coordinates: [number, number] }; properties: { name?: string; street?: string; housenumber?: string; city?: string } }[] }
    : {}
  const want = squash(name.replace(/\s+(in\s+)?(gent|ghent)$/i, ''))
  const hit = (body.features ?? []).find((f) => {
    const got = squash(f.properties.name ?? '')
    return got.length >= 5 && want.length >= 5 && (got.includes(want) || want.includes(got))
  })
  if (!hit) throw new Error('Deze plaats werd niet gevonden.')
  const p = hit.properties
  const [lon, lat] = hit.geometry.coordinates
  return { lat, lon, label: [p.name, [p.street, p.housenumber].filter(Boolean).join(' '), p.city].filter(Boolean).join(', ') }
}

// Eén oproep per voorstel-ronde; de coördinaten komen pas bij het berekenen, via flemishGeocode.
const suggestCache = new Map<string, string[]>()

async function flemishSuggest(q: string): Promise<string[]> {
  const cached = suggestCache.get(q)
  if (cached) return cached
  let res: Response
  try {
    res = await geoFetch('Suggestion', q)
  } catch {
    return []
  }
  if (!res.ok) return []
  const body = await res.json() as { SuggestionResult?: string[] }
  const all = body.SuggestionResult ?? []
  const sorted = [...all.filter(inGent), ...all.filter((l) => !inGent(l))].slice(0, 5)
  suggestCache.set(q, sorted)
  return sorted
}

async function call<T>(method: string, url: string, body?: unknown, signal?: AbortSignal): Promise<T> {
  // Zonder basis-URL wordt het een relatief pad, dat een native toestel niet kan opvragen.
  if (!API_URL) throw new ApiError(0, 'Serveradres ontbreekt: EXPO_PUBLIC_API_URL was niet ingesteld toen de app gebouwd werd.')
  const headers: Record<string, string> = { Accept: 'application/json' }
  if (body !== undefined) headers['Content-Type'] = 'application/json'
  if (sessionCookie) headers.Cookie = sessionCookie

  const res = await fetch(`${API_URL}${url}`, {
    method,
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
    credentials: 'include',
    signal,
  })
  captureCookie(res)

  if (res.status === 204) return undefined as T
  const text = await res.text()
  let data: unknown = null
  try {
    data = text ? JSON.parse(text) : null
  } catch {
    data = text
  }

  if (!res.ok) {
    // Een mislukte aanmelding is zelf ook een 401; die moet geen afmelding uitlokken.
    if (res.status === 401 && !/^\/api\/friends\/(login|register)/.test(url)) {
      void clearSessionCookie()
      unauthorized?.()
    }
    const d = data as { detail?: string; title?: string; error?: string; code?: string } | string | null
    const msg =
      typeof d === 'string' ? d : d?.detail || d?.error || d?.title || `${res.status} ${res.statusText}`
    throw new ApiError(res.status, msg, typeof d === 'object' ? d?.code : undefined)
  }
  return data as T
}

export const api = {
  parkings: () => call<Parking[]>('GET', '/api/parkings'),
  parking: (slug: string) => call<Parking>('GET', `/api/parkings/${slug}`),
  history: (slug: string, hours = 24) => call<Point[]>('GET', `/api/parkings/${slug}/history?hours=${hours}`),
  trend: (slug: string, days = 60) => call<Trend>('GET', `/api/parkings/${slug}/trend?days=${days}`),
  stats: () => call<Stats>('GET', '/api/stats'),
  /** De lage-emissiezone als GeoJSON. Verandert vrijwel nooit; één keer per bezoek volstaat. */
  lez: () => call<GeoJsonCollection>('GET', '/api/lez'),
  routePlan: (payload: RoutePlanRequest) => call<RoutePlanResult>('POST', '/api/route/plan', payload),
  suggest: flemishSuggest,
  geocode: flemishGeocode,
  placeByName,
  ezPark: (payload: EzParkRequest, signal?: AbortSignal) => call<EzParkResult>('POST', '/api/route/ezpark', payload, signal),
  transit: {
    stops: () => call<TransitStop[]>('GET', '/api/transit/stops'),
    departures: (stopId: string) => call<TransitDeparturesResult>('GET', `/api/transit/stops/${encodeURIComponent(stopId)}/departures?count=8`),
    route: (payload: TransitRouteRequest) => call<TransitRouteResult>('POST', '/api/transit/route', payload),
  },
  events: () => call<GentEvent[]>('GET', '/api/events').then((list) => list.map(withLiveState)),
  hotspots: (date?: string) => call<HotspotsResponse>('GET', date ? `/api/hotspots?date=${date}` : '/api/hotspots'),
  event: (id: string) => call<GentEventDetail>('GET', `/api/events/${encodeURIComponent(id)}`).then((d) => ({ ...d, event: withLiveState(d.event) })),
  meta: () => call<Meta>('GET', '/api/meta'),

  /** De vriendenservice: alles hier vraagt een aanmelding (cookie), behalve register en login. */
  friends: {
    me: () => call<FriendSessionInfo>('GET', '/api/friends/me'),
    register: (b: { username: string; email: string; password: string; avatar?: string }) =>
      call<FriendSessionInfo>('POST', '/api/friends/register', b),
    login: (identifier: string, password: string) =>
      call<FriendSessionInfo>('POST', '/api/friends/login', { identifier, password }),
    logout: () => call<void>('POST', '/api/friends/logout'),
    settings: (b: { shareLocation?: boolean; showFriendsOnMap?: boolean; avatar?: string; clearAvatar?: boolean }) =>
      call<FriendMe>('PUT', '/api/friends/me', b),
    location: (lat: number, lon: number) => call<void>('POST', '/api/friends/location', { lat, lon }),
    overview: () => call<FriendsOverview>('GET', '/api/friends/overview'),
    request: (username: string) => call<void>('POST', '/api/friends/requests', { username }),
    accept: (id: string) => call<void>('POST', `/api/friends/requests/${id}/accept`),
    remove: (id: string) => call<void>('DELETE', `/api/friends/${id}`),
    interest: (eventId: string, on: boolean) =>
      call<void>(on ? 'PUT' : 'DELETE', `/api/friends/interests/${encodeURIComponent(eventId)}`),
    chats: {
      list: () => call<ChatConversation[]>('GET', '/api/friends/chats'),
      get: (conversationId: string) => call<ChatConversation>('GET', `/api/friends/chats/${conversationId}`),
      createDirect: (friendId: string) =>
        call<{ conversationId: string }>('POST', `/api/friends/chats/direct/${friendId}`),
      createGroup: (body: { groupName: string; groupImageUrl?: string | null; initialMemberIds?: string[] }) =>
        call<{ conversationId: string }>('POST', '/api/friends/chats/group', body),
      sendMessage: (conversationId: string, content: string) =>
        call<void>('POST', `/api/friends/chats/${conversationId}/messages`, { content }),
      addMember: (conversationId: string, username: string) =>
        call<void>('POST', `/api/friends/chats/${conversationId}/members`, { username }),
    },
    linkups: {
      list: (conversationId: string) => call<Linkup[]>('GET', `/api/friends/chats/${conversationId}/linkups`),
      create: (conversationId: string, b: { placeName: string; lat: number; lon: number; eventId?: string | null }) =>
        call<Linkup>('POST', `/api/friends/chats/${conversationId}/linkups`, b),
      respond: (id: string, status: 'accepted' | 'declined') => call<void>('POST', `/api/friends/linkups/${id}/respond`, { status }),
      travel: (id: string, body: LinkupTravelBody) => call<void>('PUT', `/api/friends/linkups/${id}/travel`, body),
      arrived: (id: string) => call<void>('POST', `/api/friends/linkups/${id}/arrived`),
      cancel: (id: string) => call<void>('DELETE', `/api/friends/linkups/${id}`),
    },
  },
}
