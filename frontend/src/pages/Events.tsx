import { useEffect, useMemo, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api'
import { tagLabel } from '../eventTags'
import { EventGridSkeleton } from '../components/Skeleton'
import { useReveal } from '../hooks/useReveal'
import type { GentEvent } from '../types'

const dateFmt = new Intl.DateTimeFormat('nl-BE', { timeZone: 'Europe/Brussels', day: 'numeric', month: 'short' })
const weekdayFmt = new Intl.DateTimeFormat('nl-BE', { timeZone: 'Europe/Brussels', weekday: 'long' })
const timeFmt = new Intl.DateTimeFormat('nl-BE', { timeZone: 'Europe/Brussels', hour: '2-digit', minute: '2-digit' })

const PAGE_SIZE = 10
const CARD_TAGS = 3
const FILTER_TAGS = 10

type Filter = 'all' | 'week' | 'free'

function Icon({ d }: { d: string }) {
  return (
    <svg className="event-ico" viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      <path d={d} />
    </svg>
  )
}

const ICON_CLOCK = 'M12 7v5l3 2M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18Z'
const ICON_PIN = 'M12 21s7-6.2 7-11a7 7 0 1 0-14 0c0 4.8 7 11 7 11ZM12 12a2 2 0 1 0 0-4 2 2 0 0 0 0 4Z'

function EventCard({ event, featured = false }: { event: GentEvent; featured?: boolean }) {
  const [imageFailed, setImageFailed] = useState(false)
  const start = event.startsAtUtc ? new Date(event.startsAtUtc) : null
  const showImage = event.coverImageUrl && !imageFailed

  return (
    <Link data-reveal className={`card event-card${featured ? ' event-card-featured' : ''}`} to={`/events/${encodeURIComponent(event.id)}`}>
      <div className="event-cover">
        {showImage ? (
          <img src={event.coverImageUrl!} alt={event.coverCaption ?? event.name} loading="lazy" referrerPolicy="no-referrer" onError={() => setImageFailed(true)} />
        ) : (
          <div className="event-cover-fallback" aria-hidden="true">{event.name.slice(0, 1).toUpperCase()}</div>
        )}
        {start && (
          <div className="event-date">
            <b>{dateFmt.format(start).split(' ')[0]}</b>
            <span>{dateFmt.format(start).split(' ')[1]?.replace('.', '')}</span>
          </div>
        )}
        {event.isHappeningNow && <span className="event-live">Nu bezig</span>}
        {event.ticketPriceLabel && <span className="event-cover-price">{event.ticketPriceLabel}</span>}
      </div>
      <div className="event-body">
        <h3>{event.name}</h3>
        {start && <p className="event-meta event-when"><Icon d={ICON_CLOCK} />{weekdayFmt.format(start)} · {timeFmt.format(start)}</p>}
        {event.place && <p className="event-meta event-place"><Icon d={ICON_PIN} />{event.place}</p>}
        <div className="event-foot">
          {event.socialSummary && <span>{event.socialSummary}</span>}
          {event.isOnline && <span className="event-price">Online</span>}
        </div>
        {!!event.tags?.length && (
          <div className="event-tags">
            {event.tags.slice(0, CARD_TAGS).map((t) => <span key={t} className="event-tag">{tagLabel(t)}</span>)}
            {event.tags.length > CARD_TAGS && <span className="event-tag" title={event.tags.slice(CARD_TAGS).map(tagLabel).join(', ')}>+{event.tags.length - CARD_TAGS}</span>}
          </div>
        )}
      </div>
    </Link>
  )
}

export function Events() {
  const [events, setEvents] = useState<GentEvent[]>([])
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [query, setQuery] = useState('')
  const [filter, setFilter] = useState<Filter>('all')
  const [tag, setTag] = useState<string | null>(null)
  const [count, setCount] = useState(PAGE_SIZE)
  const sentinelRef = useRef<HTMLDivElement>(null)
  const heroRef = useRef<HTMLElement>(null)
  const gridRef = useRef<HTMLDivElement>(null)

  useEffect(() => {
    let cancelled = false
    api.events()
      .then((rows) => { if (!cancelled) setEvents(rows) })
      .catch((err) => { if (!cancelled) setError(err instanceof Error ? err.message : 'De evenementen konden niet worden opgehaald.') })
      .finally(() => { if (!cancelled) setLoading(false) })
    return () => { cancelled = true }
  }, [])

  // De meest voorkomende tags onder de komende evenementen, als filter.
  const popularTags = useMemo(() => {
    const now = Date.now()
    const counts = new Map<string, number>()
    for (const e of events) {
      if (e.isPast || (!e.isHappeningNow && e.startsAtUtc && new Date(e.startsAtUtc).getTime() < now)) continue
      for (const t of e.tags ?? []) counts.set(t, (counts.get(t) ?? 0) + 1)
    }
    return [...counts].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0])).slice(0, FILTER_TAGS)
  }, [events])

  const visible = useMemo(() => {
    const now = Date.now()
    const weekAhead = now + 7 * 24 * 3600 * 1000
    const q = query.trim().toLowerCase()
    return events.filter((e) => {
      if (tag && !e.tags?.includes(tag)) return false
      const startedAt = e.startsAtUtc ? new Date(e.startsAtUtc).getTime() : null
      if (e.isPast || (!e.isHappeningNow && startedAt !== null && startedAt < now)) return false
      if (q && !`${e.name} ${e.place ?? ''}`.toLowerCase().includes(q)) return false
      if (filter === 'week') return e.startsAtUtc != null && new Date(e.startsAtUtc).getTime() <= weekAhead
      if (filter === 'free') return !e.ticketPriceLabel
      return true
    })
  }, [events, query, filter, tag])

  useEffect(() => { setCount(PAGE_SIZE) }, [query, filter, tag])

  const shown = visible.slice(0, count)
  const hasMore = count < visible.length

  useEffect(() => {
    const node = sentinelRef.current
    if (!node || !hasMore) return
    const observer = new IntersectionObserver((entries) => {
      if (entries[0].isIntersecting) setCount((c) => c + PAGE_SIZE)
    }, { rootMargin: '200px' })
    observer.observe(node)
    return () => observer.disconnect()
  }, [hasMore, count])

  useReveal(heroRef, [], { selector: '.events-hero > *', y: 14, stagger: 0.08 })
  useReveal(gridRef, [shown.length, loading], { y: 24, stagger: 0.05 })

  return (
    <>
      <section className="events-hero" ref={heroRef}>
        <div>
          <h1>Evenementen in Gent</h1>
          <p>Wat er binnenkort te doen is. Kom je met de wagen? Check de bezetting van de parkings op de kaart.</p>
        </div>
        <div className="event-tools">
          <input className="input" type="search" placeholder="Zoek op naam of plaats" value={query} onChange={(e) => setQuery(e.target.value)} />
          <div className="event-filters" role="group" aria-label="Filter">
            {([['all', 'Alles'], ['week', 'Komende 7 dagen'], ['free', 'Zonder ticketprijs']] as const).map(([key, label]) => {
              // "Alles" is geen filter: het wist ook de gekozen tag.
              const on = key === 'all' ? filter === 'all' && !tag : filter === key
              return (
                <button key={key} type="button" className={`chip${on ? ' chip-on' : ''}`} aria-pressed={on} onClick={() => { setFilter(key); if (key === 'all') setTag(null) }}>{label}</button>
              )
            })}
          </div>
          {popularTags.length > 0 && (
            <div className="event-filters" role="group" aria-label="Tags">
              {popularTags.map(([t, n]) => (
                <button key={t} type="button" className={`chip${tag === t ? ' chip-on' : ''}`} aria-pressed={tag === t} onClick={() => setTag(tag === t ? null : t)}>{tagLabel(t)} ({n})</button>
              ))}
            </div>
          )}
        </div>
      </section>

      {loading ? (
        <EventGridSkeleton />
      ) : error ? (
        <div className="empty">{error}</div>
      ) : visible.length === 0 ? (
        <div className="empty">Geen evenementen gevonden.</div>
      ) : (
        <>
          <p className="small muted event-count">{visible.length} evenement{visible.length === 1 ? '' : 'en'}</p>
          <div className="event-grid" ref={gridRef}>
            {shown.map((e, i) => <EventCard key={e.id} event={e} featured={i === 0 && filter === 'all' && !query.trim()} />)}
          </div>
          {hasMore && <div ref={sentinelRef} style={{ height: 1 }} aria-hidden="true" />}
        </>
      )}
    </>
  )
}
