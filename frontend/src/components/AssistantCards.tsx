import { Link } from 'react-router-dom'
import { tagLabel } from '../eventTags'
import type { AssistantCard, AssistantEventItem, AssistantParkingItem } from '../types'

const dayFmt = new Intl.DateTimeFormat('nl-BE', { timeZone: 'Europe/Brussels', day: 'numeric' })
const monthFmt = new Intl.DateTimeFormat('nl-BE', { timeZone: 'Europe/Brussels', month: 'short' })
const CARD_TAGS = 3

function EventRow({ e }: { e: AssistantEventItem }) {
  const start = e.startsAtUtc ? new Date(e.startsAtUtc) : null
  return (
    <Link className="acard-row" to={`/events/${encodeURIComponent(e.id)}`}>
      <span className="acard-date" aria-hidden="true">
        {start ? <><b>{dayFmt.format(start)}</b><small>{monthFmt.format(start).replace('.', '')}</small></> : <b>•</b>}
      </span>
      <span className="acard-main">
        <span className="acard-name">{e.name}</span>
        <span className="acard-sub">
          {[e.when, e.place].filter(Boolean).join(' · ')}
        </span>
        {(e.happeningNow || e.price || e.tags.length > 0) && (
          <span className="acard-tags">
            {e.happeningNow && <span className="acard-tag acard-tag-live">Nu bezig</span>}
            {e.price && <span className="acard-tag acard-tag-price">{e.price}</span>}
            {e.tags.filter((t) => t !== 'online').slice(0, CARD_TAGS).map((t) => <span key={t} className="acard-tag">{tagLabel(t)}</span>)}
          </span>
        )}
      </span>
    </Link>
  )
}

function level(pct: number) {
  return pct >= 90 ? 'crit' : pct >= 70 ? 'warn' : 'ok'
}

function ParkingRow({ p }: { p: AssistantParkingItem }) {
  const hasLive = p.freeSpaces != null
  const pct = p.occupancyPercent
  return (
    <Link className="acard-row" to={`/parking/${encodeURIComponent(p.slug)}`}>
      <span className="acard-main">
        <span className="acard-name">{p.name}</span>
        {(p.address || p.distanceMeters != null) && (
          <span className="acard-sub">{[p.address, p.distanceMeters != null ? `${p.distanceMeters} m in vogelvlucht` : null].filter(Boolean).join(' · ')}</span>
        )}
        {hasLive && pct != null ? (
          <span className="acard-meter" role="img" aria-label={`${pct}% bezet`}>
            <span className={`acard-meter-fill acard-${level(pct)}`} style={{ width: `${Math.min(100, Math.max(0, pct))}%` }} />
          </span>
        ) : null}
      </span>
      <span className="acard-figure">
        {p.open === false ? (
          <span className="acard-tag">Gesloten</span>
        ) : hasLive ? (
          <><b>{p.freeSpaces}</b><small>vrij{pct != null ? ` · ${pct}%` : ''}</small></>
        ) : (
          <><b>{p.capacity}</b><small>{p.stale ? 'meting verouderd' : 'plaatsen'}</small></>
        )}
      </span>
    </Link>
  )
}

/** De kaartjes onder een antwoord van de assistent; alles komt uit de gegevens van de server. */
export function AssistantCards({ cards }: { cards: AssistantCard[] }) {
  return (
    <>
      {cards.map((c) => (
        <section key={c.type} className="acard" aria-label={c.title}>
          <h4>{c.title}</h4>
          {c.type === 'events' && c.events?.map((e) => <EventRow key={e.id} e={e} />)}
          {c.type === 'parkings' && c.parkings?.map((p) => <ParkingRow key={p.slug} p={p} />)}
        </section>
      ))}
    </>
  )
}
