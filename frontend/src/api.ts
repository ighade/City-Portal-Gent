import type { AdminEvent, AdminParking, AdminUser, AuditEntry, StaleParking, ManualEventInput, EzParkRequest, FriendMe, FriendSessionInfo, FriendsOverview, GentEvent, GentEventDetail, HotspotsResponse, EzParkResult, GeoJsonCollection, ManualParkingRate, Meta, Parking, ParkingRate, Point, RoutePlanRequest, RoutePlanResult, Stats, StreetTariffAdmin, SyncRun, TransitRouteRequest, TransitRouteResult, TransitDeparturesResult, TransitStop, Trend, ChatConversation, Linkup, LinkupTravelBody, AssistantMessage, AssistantReply } from './types'

export class ApiError extends Error {
  constructor(public status: number, message: string, public code?: string) {
    super(message)
  }
}

const GEO = 'https://geo.api.vlaanderen.be/geolocation/v4'

interface Place { lat: number; lon: number; label: string }

const inGent = (label: string) => /\bgent\b/i.test(label)

async function flemishGeocode(q: string): Promise<Place> {
  const res = await fetch(`${GEO}/Location?c=5&q=${encodeURIComponent(q)}`)
  const body = res.ok
    ? await res.json() as { LocationResult?: Array<{ FormattedAddress?: string; Municipality?: string; Location: { Lat_WGS84: number; Lon_WGS84: number } }> }
    : {}
  const hits = body.LocationResult ?? []
  const hit = hits.find((h) => h.Municipality?.toLowerCase() === 'gent') ?? hits[0]
  if (!hit) throw new Error('Dit adres werd niet gevonden.')
  return { lat: hit.Location.Lat_WGS84, lon: hit.Location.Lon_WGS84, label: hit.FormattedAddress ?? q }
}

// Plaatsen zonder adres ("Kuipke", "Bijloke") kent de Vlaamse geolocatie niet; OpenStreetMap wel,
// beperkt tot de omgeving van Gent.
async function placeByName(name: string): Promise<Place> {
  const res = await fetch(
    `https://nominatim.openstreetmap.org/search?format=jsonv2&limit=1&bounded=1&viewbox=3.55,51.15,3.9,50.96&q=${encodeURIComponent(name)}`,
    { headers: { Accept: 'application/json' } },
  )
  const hits = res.ok ? await res.json() as Array<{ lat: string; lon: string; display_name: string }> : []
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
    ? await res.json() as { features?: Array<{ geometry: { coordinates: [number, number] }; properties: { name?: string; street?: string; housenumber?: string; city?: string } }> }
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
  const res = await fetch(`${GEO}/Suggestion?c=10&q=${encodeURIComponent(q)}`)
  if (!res.ok) return []
  const body = await res.json() as { SuggestionResult?: string[] }
  const all = body.SuggestionResult ?? []
  const sorted = [...all.filter(inGent), ...all.filter((l) => !inGent(l))].slice(0, 5)
  suggestCache.set(q, sorted)
  return sorted
}

async function call<T>(method: string, url: string, body?: unknown): Promise<T> {
  const headers: Record<string, string> = { Accept: 'application/json' }
  if (body !== undefined) headers['Content-Type'] = 'application/json'

  const res = await fetch(url, {
    method,
    headers,
    body: body === undefined ? undefined : JSON.stringify(body),
    credentials: 'same-origin',
  })

  if (res.status === 204) return undefined as T
  const text = await res.text()
  let data: unknown = null
  try {
    data = text ? JSON.parse(text) : null
  } catch {
    data = text
  }

  if (!res.ok) {
    const d = data as { detail?: string; title?: string; error?: string; code?: string } | string | null
    // Een HTML-foutpagina van nginx (bijvoorbeeld een 504) hoort niet in beeld te komen.
    const msg =
      typeof d === 'string' ? (/^\s*</.test(d) ? `Fout ${res.status}: de server antwoordde niet op tijd.` : d) : d?.detail || d?.error || d?.title || `${res.status} ${res.statusText}`
    throw new ApiError(res.status, msg, typeof d === 'object' ? d?.code : undefined)
  }
  return data as T
}

export const api = {
  assistant: {
    chat: (messages: AssistantMessage[], parkingSlug?: string) => call<AssistantReply>('POST', '/api/assistant/chat', { messages, parkingSlug }),
  },
  parkings: () => call<Parking[]>('GET', '/api/parkings'),
  parking: (slug: string) => call<Parking>('GET', `/api/parkings/${slug}`),
  parkingRates: () => call<Record<string, ParkingRate | null>>('GET', '/api/parking-rates'),
  history: (slug: string, hours = 24) => call<Point[]>('GET', `/api/parkings/${slug}/history?hours=${hours}`),
  trend: (slug: string, days = 60) => call<Trend>('GET', `/api/parkings/${slug}/trend?days=${days}`),
  stats: () => call<Stats>('GET', '/api/stats'),
  /** De lage-emissiezone als GeoJSON. Verandert vrijwel nooit; één keer per bezoek volstaat. */
  lez: () => call<GeoJsonCollection>('GET', '/api/lez'),
  routePlan: (payload: RoutePlanRequest) => call<RoutePlanResult>('POST', '/api/route/plan', payload),
  suggest: flemishSuggest,
  geocode: flemishGeocode,
  placeByName,
  ezPark: (payload: EzParkRequest) => call<EzParkResult>('POST', '/api/route/ezpark', payload),
  transit: {
    stops: () => call<TransitStop[]>('GET', '/api/transit/stops'),
    departures: (stopId: string) => call<TransitDeparturesResult>('GET', `/api/transit/stops/${encodeURIComponent(stopId)}/departures?count=8`),
    route: (payload: TransitRouteRequest) => call<TransitRouteResult>('POST', '/api/transit/route', payload),
  },
  events: () => call<GentEvent[]>('GET', '/api/events'),
  event: (id: string) => call<GentEventDetail>('GET', `/api/events/${encodeURIComponent(id)}`),
  hotspots: (date?: string) => call<HotspotsResponse>('GET', date ? `/api/hotspots?date=${date}` : '/api/hotspots'),
  meta: () => call<Meta>('GET', '/api/meta'),

  /** De vriendenservice: alles hier vraagt een aanmelding (cookie), behalve register en login. */
  friends: {
    me: () => call<FriendSessionInfo>('GET', '/api/friends/me'),
    favoriteParkings: () => call<string[]>('GET', '/api/friends/favorite-parkings'),
    favoriteParking: (slug: string, on: boolean) =>
      call<void>(on ? 'PUT' : 'DELETE', `/api/friends/favorite-parkings/${encodeURIComponent(slug)}`),
    register: (b: { username: string; email: string; password: string; avatar?: string }) =>
      call<FriendSessionInfo>('POST', '/api/friends/register', b),
    login: (identifier: string, password: string) =>
      call<FriendSessionInfo>('POST', '/api/friends/login', { identifier, password }),
    logout: () => call<void>('POST', '/api/friends/logout'),
    forgotPassword: (email: string) => call<void>('POST', '/api/friends/forgot-password', { email }),
    resetPassword: (token: string, password: string) =>
      call<void>('POST', '/api/friends/reset-password', { token, password }),
    settings: (b: { shareLocation?: boolean; showFriendsOnMap?: boolean; avatar?: string; clearAvatar?: boolean; mailEventTips?: boolean }) =>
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
      createGroup: (body: { groupName?: string; groupImageUrl?: string | null; initialMemberIds?: string[] }) =>
        call<{ conversationId: string }>('POST', '/api/friends/chats/group', body),
      sendMessage: (conversationId: string, content: string) =>
        call<void>('POST', `/api/friends/chats/${conversationId}/messages`, { content }),
      addMember: (conversationId: string, username: string) =>
        call<void>('POST', `/api/friends/chats/${conversationId}/members`, { username }),
      removeMember: (conversationId: string, memberId: string) =>
        call<void>('DELETE', `/api/friends/chats/${conversationId}/members/${memberId}`),
      deleteGroup: (conversationId: string) =>
        call<void>('DELETE', `/api/friends/chats/${conversationId}`),
      shareEvent: (conversationId: string, eventId: string) =>
        call<void>('POST', `/api/friends/chats/${conversationId}/events`, { eventId }),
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

  /**
   * Beheer. Extern komt hier altijd een 401 uit — de identiteitskoppen worden alleen door de
   * LAN-ingang (:8105) gezet, zie het Caddyfile. Het scherm gebruikt dat als de vraag "mag ik
   * hier beheren": lukt /whoami, dan verschijnt de beheerpagina.
   */
  admin: {
    whoami: () => call<{ email: string; name: string; isAdmin: boolean }>('GET', '/api/admin/whoami'),
    login: (email: string, password: string) =>
      call<{ email: string; name: string; isAdmin: boolean }>('POST', '/api/admin/login', { email, password }),
    logout: () => call<void>('POST', '/api/admin/logout'),
    sync: () => call<SyncRun>('POST', '/api/admin/sync'),
    backfill: () => call<{ added: number }>('POST', '/api/admin/backfill'),
    tagEvents: () => call<{ started: boolean; message: string }>('POST', '/api/admin/events/tag'),
    runs: (take = 50) => call<SyncRun[]>('GET', `/api/admin/runs?take=${take}`),
    streetTariffs: () => call<StreetTariffAdmin[]>('GET', '/api/admin/street-tariffs'),
    updateStreetTariffs: (rows: StreetTariffAdmin[]) =>
      call<void>('PUT', '/api/admin/street-tariffs', rows),
    parkings: () => call<AdminParking[]>('GET', '/api/admin/parkings'),
    createParking: (parking: {
      name: string
      address: string
      latitude: number
      longitude: number
      rate: ManualParkingRate
    }) => call<AdminParking>('POST', '/api/admin/parkings', parking),
    updateParkingRate: (slug: string, rate: ManualParkingRate) =>
      call<ManualParkingRate>('PUT', `/api/admin/parkings/${encodeURIComponent(slug)}/rate`, rate),
    deleteParkingRate: (slug: string) =>
      call<void>('DELETE', `/api/admin/parkings/${encodeURIComponent(slug)}/rate`),
    deleteParking: (slug: string) =>
      call<void>('DELETE', `/api/admin/parkings/${encodeURIComponent(slug)}`),
    events: () => call<AdminEvent[]>('GET', '/api/admin/events'),
    createEvent: (event: ManualEventInput) => call<AdminEvent>('POST', '/api/admin/events', event),
    deleteEvent: (id: string) => call<void>('DELETE', `/api/admin/events/${encodeURIComponent(id)}`),
    users: (q = '') => call<AdminUser[]>('GET', `/api/admin/users?q=${encodeURIComponent(q)}`),
    suspendUser: (id: string) => call<void>('POST', `/api/admin/users/${id}/suspend`),
    unsuspendUser: (id: string) => call<void>('POST', `/api/admin/users/${id}/unsuspend`),
    deleteUser: (id: string) => call<void>('DELETE', `/api/admin/users/${id}`),
    audit: (take = 30) => call<AuditEntry[]>('GET', `/api/admin/audit?take=${take}`),
    stale: (minutes = 30) => call<StaleParking[]>('GET', `/api/admin/stale?minutes=${minutes}`),
  },
}
