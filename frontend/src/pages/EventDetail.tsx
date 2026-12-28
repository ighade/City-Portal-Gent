import { Fragment, useEffect, useMemo, useRef, useState } from 'react'
import type { ReactNode } from 'react'
import { Link, useNavigate, useParams } from 'react-router-dom'
import { api, ApiError } from '../api'
import { LinkupButton } from '../components/Linkups'
import { EventParkings } from '../components/EventParkings'
import { EventDetailSkeleton } from '../components/Skeleton'
import { tagLabel } from '../eventTags'
import { useReveal } from '../hooks/useReveal'
import type { GentEventDetail } from '../types'

const dateFmt = new Intl.DateTimeFormat('nl-BE', { timeZone: 'Europe/Brussels', weekday: 'long', day: 'numeric', month: 'long' })
const timeFmt = new Intl.DateTimeFormat('nl-BE', { timeZone: 'Europe/Brussels', hour: '2-digit', minute: '2-digit' })

const URL_RE = /https?:\/\/[^\s<>"']+/g
const TICKET_RE = /ticket|eventbrite|patronbase|paylogic|eventix|xceed|\bra\.co|tix|kaartje|billet/i

// Facebook verpakt links soms in een doorverwijzing (l.facebook.com/l.php?u=...).
function clean(raw: string): string {
  const url = raw.replace(/[).,;:!?]+$/, '')
  try {
    const u = new URL(url)
    if (/(^|\.)facebook\.com$/.test(u.hostname) && u.pathname === '/l.php') return u.searchParams.get('u') ?? url
  } catch {
    // geen geldige URL; laat staan
  }
  return url
}

function linkify(text: string): ReactNode[] {
  const out: ReactNode[] = []
  let last = 0
  for (const m of text.matchAll(URL_RE)) {
    const start = m.index ?? 0
    out.push(text.slice(last, start))
    const href = clean(m[0])
    out.push(<a key={start} href={href} target="_blank" rel="noreferrer noopener">{href}</a>)
    last = start + m[0].replace(/[).,;:!?]+$/, '').length
  }
  out.push(text.slice(last))
  return out.map((n, i) => <Fragment key={i}>{n}</Fragment>)
}

function ticketLinks(description: string | null | undefined): string[] {
  const urls = (description?.match(URL_RE) ?? []).map(clean)
  return [...new Set(urls.filter((u) => TICKET_RE.test(u)))]
}

function host(url: string): string {
  try {
    return new URL(url).hostname.replace(/^www\./, '')
  } catch {
    return url
  }
}

export function EventDetail() {
  const { id = '' } = useParams()
  const navigate = useNavigate()
  const [data, setData] = useState<GentEventDetail | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [imageFailed, setImageFailed] = useState(false)
  // null = niet aangemeld bij de vriendenservice: dan tonen we geen knop.
  const [interested, setInterested] = useState<boolean | null>(null)

  useEffect(() => {
    let cancelled = false
    api.friends.me()
      .then((s) => { if (!cancelled) setInterested(s.interests.includes(id)) })
      .catch(() => { if (!cancelled) setInterested(null) })
    return () => { cancelled = true }
  }, [id])

  async function toggleInterest() {
    if (interested === null) return
    const next = !interested
    setInterested(next)
    try {
      await api.friends.interest(id, next)
    } catch {
      setInterested(!next)
    }
  }

  useEffect(() => {
    let cancelled = false
    setData(null)
    setError(null)
    api.event(id)
      .then((d) => { if (!cancelled) setData(d) })
      .catch((err) => {
        if (cancelled) return
        setError(err instanceof ApiError && err.status === 404 ? 'Dit evenement bestaat niet (meer).' : 'Het evenement kon niet worden opgehaald.')
      })
    return () => { cancelled = true }
  }, [id])

  const tickets = useMemo(() => ticketLinks(data?.description), [data])
  const pageRef = useRef<HTMLDivElement>(null)
  useReveal(pageRef, [data?.event.id], { selector: '[data-reveal]', y: 16, stagger: 0.09 })
  useReveal(pageRef, [data?.event.id], { selector: '.event-hero-shade > *, .event-facts > div, .event-actions > *', y: 10, stagger: 0.05, delay: 0.25, duration: 0.4 })

  if (error) return <div className="empty">{error} <Link to="/events">Terug naar alle evenementen</Link></div>
  if (!data) return <EventDetailSkeleton />

  const { event, description } = data
  const start = event.startsAtUtc ? new Date(event.startsAtUtc) : null
  const canRoute = !event.isOnline && !!event.place

  return (
    <div ref={pageRef}>
      <Link className="back" to="/events" data-reveal>← Alle evenementen</Link>
      <article className="event-detail card" data-reveal>
        <div className="event-hero">
          {event.coverImageUrl && !imageFailed ? (
            <img
              className="event-detail-cover"
              src={event.coverImageUrl}
              alt={event.coverCaption ?? event.name}
              referrerPolicy="no-referrer"
              onError={() => setImageFailed(true)}
            />
          ) : (
            <div className="event-hero-fallback" aria-hidden="true">{event.name.slice(0, 1).toUpperCase()}</div>
          )}
          <div className="event-hero-shade">
            {event.isHappeningNow && <span className="event-live-inline">Nu bezig</span>}
            <h1>{event.name}</h1>
          </div>
        </div>

        <div className="event-detail-grid">
          <div className="event-detail-main">
            {description ? (
              <>
                <h2 className="event-section">Over dit evenement</h2>
                <div className="event-description">{linkify(description)}</div>
              </>
            ) : (
              <p className="muted">Geen beschrijving beschikbaar.</p>
            )}
          </div>

          <aside className="event-side">
            <dl className="event-facts">
              {start && (
                <div>
                  <dt>Wanneer</dt>
                  <dd>{dateFmt.format(start)}<br /><span className="muted">{timeFmt.format(start)}</span></dd>
                </div>
              )}
              {event.place && <div><dt>Waar</dt><dd>{event.place}</dd></div>}
              {event.isOnline && <div><dt>Waar</dt><dd>Online evenement</dd></div>}
              {event.ticketPriceLabel && <div><dt>Prijs</dt><dd><span className="event-price">{event.ticketPriceLabel}</span></dd></div>}
              {event.socialSummary && <div><dt>Interesse</dt><dd>{event.socialSummary}</dd></div>}
              {!!event.tags?.length && <div><dt>Tags</dt><dd className="event-tags">{event.tags.map((t) => <span key={t} className="event-tag">{tagLabel(t)}</span>)}</dd></div>}
            </dl>

            <div className="event-actions">
              {tickets.map((url) => (
                <a key={url} className="btn btn-primary" href={url} target="_blank" rel="noreferrer noopener">
                  Tickets kopen <small>({host(url)})</small>
                </a>
              ))}
              {canRoute && (
                <button
                  type="button"
                  className={`btn${tickets.length === 0 ? ' btn-primary' : ''}`}
                  onClick={() => navigate('/route', { state: { destination: { place: event.place, name: event.name } } })}
                >
                  Route naar dit evenement
                </button>
              )}
              {canRoute && interested !== null && (
                <LinkupButton place={{ placeName: event.name, search: event.place, eventId: event.id }}>Linkup hier</LinkupButton>
              )}
              {interested !== null && (
                <button type="button" className={`btn${interested ? ' btn-primary' : ''}`} onClick={toggleInterest} aria-pressed={interested}>
                  {interested ? '★ Geïnteresseerd' : '☆ Ik ben geïnteresseerd'}
                </button>
              )}
              {event.url && <a className="btn" href={event.url} target="_blank" rel="noreferrer noopener">Bekijk op Facebook</a>}
            </div>
            {tickets.length === 0 && description && (
              <p className="muted small">In de beschrijving staat geen ticketlink.</p>
            )}
          </aside>
        </div>
      </article>
      <div data-reveal><EventParkings event={event} /></div>
    </div>
  )
}
