import { useCallback, useEffect, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { api, ApiError } from '../api'
import { distanceMeters } from '../rentalBikes'
import { LinkupRoutes } from './LinkupRoutes'
import type { FriendMe, Linkup, LinkupMode, LinkupParticipant } from '../types'

const message = (err: unknown) => (err instanceof ApiError || err instanceof Error ? err.message : 'Er ging iets mis.')

const MODE_LABEL: Record<LinkupMode, string> = { foot: 'Te voet', bike: 'Fiets', car: 'Auto', transit: 'OV' }

/** Binnen deze afstand van de plek telt iemand als aangekomen. */
const ARRIVED_METERS = 100
const POSITION_CHECK_MS = 30_000

const timeFmt = new Intl.DateTimeFormat('nl-BE', { timeZone: 'Europe/Brussels', hour: '2-digit', minute: '2-digit' })
const time = (value: string | number | Date) => timeFmt.format(new Date(value))

function currentPosition(): Promise<{ lat: number; lon: number }> {
  return new Promise((resolve, reject) => {
    if (!navigator.geolocation) return reject(new Error('Locatie wordt niet ondersteund door deze browser.'))
    navigator.geolocation.getCurrentPosition(
      (p) => resolve({ lat: p.coords.latitude, lon: p.coords.longitude }),
      () => reject(new Error('Je locatie is niet beschikbaar.')),
      { enableHighAccuracy: false, timeout: 8000 },
    )
  })
}

function useNow(everyMs = 30_000): number {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const t = window.setInterval(() => setNow(Date.now()), everyMs)
    return () => window.clearInterval(t)
  }, [everyMs])
  return now
}

/** "over 12 min" / "over 1 u 5 min" / "nu". */
function inMinutes(at: number, now: number): string {
  const m = Math.round((at - now) / 60_000)
  if (m <= 0) return 'nu'
  if (m < 60) return `over ${m} min`
  return `over ${Math.floor(m / 60)} u${m % 60 ? ` ${m % 60} min` : ''}`
}

interface Summary {
  coming: number
  arrived: number
  /** Komt wel, maar heeft nog geen route of aankomst gekozen. */
  unknown: number
  pending: number
  /** Wanneer de laatste deelnemer met een bekende aankomst er is. */
  lastEta: number | null
  everyoneThere: boolean
}

function summarize(participants: LinkupParticipant[]): Summary {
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

function headline(s: Summary, now: number): string {
  if (s.everyoneThere) return 'Iedereen is er 🎉'
  if (s.lastEta === null) return s.coming > 0 ? 'Nog niemand heeft een aankomst gekozen' : 'Nog niemand heeft toegezegd'
  const hint = s.unknown + s.pending > 0 ? ' (van wie al een aankomst weet)' : ''
  return `Iedereen is er rond ${time(s.lastEta)} · ${inMinutes(s.lastEta, now)}${hint}`
}

function rank(p: LinkupParticipant): [number, number] {
  if (p.arrivedAtUtc) return [0, new Date(p.arrivedAtUtc).getTime()]
  if (p.status === 'accepted') return p.etaAtUtc ? [1, new Date(p.etaAtUtc).getTime()] : [2, 0]
  if (p.status === 'pending') return [3, 0]
  return [4, 0]
}

/** Wie wanneer aankomt, gesorteerd van eerst naar laatst. */
function ArrivalBoard({ participants, meId, now }: { participants: LinkupParticipant[]; meId: string; now: number }) {
  const rows = [...participants].sort((a, b) => {
    const [ra, ta] = rank(a)
    const [rb, tb] = rank(b)
    return ra - rb || ta - tb || a.username.localeCompare(b.username)
  })
  return (
    <ol className="linkup-board">
      {rows.map((p) => {
        const eta = p.etaAtUtc ? new Date(p.etaAtUtc).getTime() : null
        let when: string
        let state = ''
        if (p.arrivedAtUtc) {
          when = `er sinds ${time(p.arrivedAtUtc)}`
          state = 'is-arrived'
        } else if (p.status === 'declined') {
          when = 'komt niet'
          state = 'is-out'
        } else if (p.status === 'pending') {
          when = 'nog geen antwoord'
          state = 'is-out'
        } else if (eta !== null) {
          when = `${time(eta)} · ${inMinutes(eta, now)}`
        } else {
          when = 'komt · nog geen route'
          state = 'is-out'
        }
        const how = !p.arrivedAtUtc && p.status === 'accepted' && p.mode ? MODE_LABEL[p.mode] : null
        const calculated = !p.arrivedAtUtc && p.etaComputedAtUtc ? `berekend om ${time(p.etaComputedAtUtc)}` : null
        return (
          <li key={p.userId} className={`linkup-board-row ${state}`}>
            <span className="linkup-name">{p.username}{p.userId === meId ? ' (jij)' : ''}</span>
            <span className="linkup-board-when">{when}</span>
            {(how || calculated) && <span className="linkup-board-sub">{[how, p.parkingName ? `parkeren: ${p.parkingName}` : null, calculated].filter(Boolean).join(' · ')}</span>}
          </li>
        )
      })}
    </ol>
  )
}

/** Het volledige scherm van één linkup: wie wanneer aankomt, je antwoord en de kaart met routes. */
function LinkupSheet({ linkup, me, onClose, onChanged }: { linkup: Linkup; me: FriendMe; onClose: () => void; onChanged: () => void }) {
  const now = useNow()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const mine = linkup.participants.find((p) => p.userId === me.id)
  const status = mine?.status ?? 'pending'
  const arrived = mine?.arrivedAtUtc != null
  const creator = linkup.participants.find((p) => p.userId === linkup.createdByUserId)
  const summary = summarize(linkup.participants)

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') onClose() }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onClose])

  async function run(action: () => Promise<void>, closeAfter = false) {
    setBusy(true)
    setError(null)
    try {
      await action()
      onChanged()
      if (closeAfter) onClose()
    } catch (err) {
      setError(message(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="modal-overlay" onMouseDown={(e) => { if (e.target === e.currentTarget) onClose() }}>
      <div className="linkup-sheet" role="dialog" aria-modal="true" aria-label={`Linkup ${linkup.placeName}`}>
        <div className="linkup-sheet-head">
          <div>
            <h3>📍 {linkup.eventId ? <Link to={`/events/${encodeURIComponent(linkup.eventId)}`}>{linkup.placeName}</Link> : linkup.placeName}</h3>
            <div className="linkup-when">Gestart om {time(linkup.createdAtUtc)}{creator ? ` door ${creator.username}` : ''}</div>
          </div>
          <div className="linkup-sheet-buttons">
            {linkup.createdByUserId === me.id && (
              <button className="btn btn-ghost btn-sm" disabled={busy} onClick={() => void run(() => api.friends.linkups.cancel(linkup.id), true)}>Linkup annuleren</button>
            )}
            <button className="btn btn-sm" onClick={onClose}>Sluiten</button>
          </div>
        </div>

        <div className="linkup-sheet-body">
          <section className="linkup-side">
            <div className={`linkup-headline${summary.everyoneThere ? ' is-done' : ''}`}>
              <strong>{headline(summary, now)}</strong>
              <span className="muted">
                {summary.arrived} van {summary.coming} aangekomen
                {summary.unknown > 0 ? ` · ${summary.unknown} zonder route` : ''}
                {summary.pending > 0 ? ` · ${summary.pending} zonder antwoord` : ''}
              </span>
            </div>

            <ArrivalBoard participants={linkup.participants} meId={me.id} now={now} />

            {!arrived && (
              <div className="linkup-actions">
                {status === 'pending' && (<>
                  <button className="btn btn-primary btn-sm" disabled={busy} onClick={() => void run(() => api.friends.linkups.respond(linkup.id, 'accepted'))}>Ik kom</button>
                  <button className="btn btn-sm" disabled={busy} onClick={() => void run(() => api.friends.linkups.respond(linkup.id, 'declined'))}>Ik kom niet</button>
                </>)}
                {status === 'declined' && (
                  <button className="btn btn-sm" disabled={busy} onClick={() => void run(() => api.friends.linkups.respond(linkup.id, 'accepted'))}>Toch komen</button>
                )}
                {status === 'accepted' && (
                  <button className="btn btn-primary btn-sm" disabled={busy} onClick={() => void run(() => api.friends.linkups.arrived(linkup.id))}>Ik ben aangekomen</button>
                )}
              </div>
            )}
            {error && <div className="linkup-error">{error}</div>}
          </section>

          <section className="linkup-main">
            {status === 'accepted' && !arrived
              ? <LinkupRoutes linkup={linkup} me={me} onSaved={onChanged} />
              : <p className="muted">{arrived ? 'Je bent aangekomen.' : status === 'declined' ? 'Je komt niet.' : 'Antwoord met “Ik kom” om je route te plannen.'}</p>}
          </section>
        </div>
      </div>
    </div>
  )
}

/**
 * De linkups van een chat als compacte regels (geen scrollend paneltje); een klik opent het volledige scherm.
 * Markeert je ook als aangekomen zodra je binnen 100 m van de plek komt.
 */
export function LinkupBar({ conversationId, me, openId, onOpenChange }: {
  conversationId: string
  me: FriendMe
  openId: string | null
  onOpenChange: (id: string | null) => void
}) {
  const [linkups, setLinkups] = useState<Linkup[]>([])
  const arriving = useRef(new Set<string>())
  const now = useNow()

  const load = useCallback(async () => {
    try {
      setLinkups(await api.friends.linkups.list(conversationId))
    } catch {
      /* de lijst probeert het over tien seconden opnieuw */
    }
  }, [conversationId])

  useEffect(() => {
    setLinkups([])
    void load()
    const t = window.setInterval(() => void load(), 10_000)
    return () => window.clearInterval(t)
  }, [load])

  const waiting = linkups.filter((l) => {
    const mine = l.participants.find((p) => p.userId === me.id)
    return mine?.status === 'accepted' && !mine.arrivedAtUtc
  })
  const waitingKey = waiting.map((l) => l.id).join()

  useEffect(() => {
    if (waiting.length === 0 || !navigator.geolocation) return
    let alive = true
    const check = async () => {
      let here: { lat: number; lon: number }
      try {
        here = await currentPosition()
      } catch {
        return
      }
      for (const l of waiting) {
        if (!alive || arriving.current.has(l.id) || distanceMeters(here, l) > ARRIVED_METERS) continue
        arriving.current.add(l.id)
        try {
          await api.friends.linkups.arrived(l.id)
          await load()
        } catch {
          arriving.current.delete(l.id)
        }
      }
    }
    void check()
    const t = window.setInterval(() => void check(), POSITION_CHECK_MS)
    return () => {
      alive = false
      window.clearInterval(t)
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [waitingKey, load])

  const open = linkups.find((l) => l.id === openId) ?? null
  const close = useCallback(() => onOpenChange(null), [onOpenChange])

  return (
    <>
      {linkups.length > 0 && (
        <div className="linkup-bar">
          {linkups.map((l) => {
            const s = summarize(l.participants)
            return (
              <button key={l.id} type="button" className="linkup-bar-item" onClick={() => onOpenChange(l.id)}>
                <span className="linkup-bar-place">📍 {l.placeName}</span>
                <span className="linkup-bar-state">{headline(s, now)}</span>
                <span className="linkup-bar-open">Bekijk ›</span>
              </button>
            )
          })}
        </div>
      )}
      {open && <LinkupSheet linkup={open} me={me} onClose={close} onChanged={() => void load()} />}
    </>
  )
}
