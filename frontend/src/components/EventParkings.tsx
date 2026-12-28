import { useEffect, useMemo, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { api } from '../api'
import { useApp } from '../context/AppContext'
import { locatePlace } from '../eventGeo'
import { useReveal } from '../hooks/useReveal'
import { distanceMeters } from '../rentalBikes'
import type { GentEvent, Parking, ParkingRate } from '../types'
import { FavoriteButton, FavoriteMessage, useFavoriteParkings } from './FavoriteParking'
import { estimateCost, ManualRateInfo } from './RateInfo'
import { ListSkeleton } from './Skeleton'

export function EventParkings({ event }: { event: GentEvent }) {
  const { parkings, loading, error: parkingError } = useApp()
  const listRef = useRef<HTMLDivElement>(null)
  const [location, setLocation] = useState<{ lat: number; lon: number } | null>(null)
  const [locationState, setLocationState] = useState<'loading' | 'ready' | 'missing'>('loading')
  const [rates, setRates] = useState<Record<string, ParkingRate | null> | null>(null)
  const [rateError, setRateError] = useState(false)
  const [hours, setHours] = useState(2)
  const favorites = useFavoriteParkings()

  useEffect(() => {
    let active = true
    setLocation(null)
    if (event.isOnline || !event.place) {
      setLocationState('missing')
    } else {
      setLocationState('loading')
      locatePlace(event.place).then((point) => {
        if (active) { setLocation(point); setLocationState(point ? 'ready' : 'missing') }
      }).catch(() => { if (active) setLocationState('missing') })
    }
    return () => { active = false }
  }, [event.place, event.isOnline])

  useEffect(() => {
    let active = true
    api.parkingRates().then((data) => { if (active) setRates(data) })
      .catch(() => { if (active) setRateError(true) })
    return () => { active = false }
  }, [])

  const nearby = useMemo(() => {
    if (!location) return []
    return parkings.filter((p) => p.kind !== 'bicycle' && p.isPublic)
      .map((parking) => ({ parking, distance: distanceMeters(location, parking) }))
      .filter((item) => item.distance <= 800)
      .sort((a, b) => Number(favorites.favorites.includes(b.parking.slug)) - Number(favorites.favorites.includes(a.parking.slug)) || a.distance - b.distance)
  }, [location, parkings, favorites.favorites])

  useReveal(listRef, [nearby])

  const eventStart = event.startsAtUtc ? new Date(event.startsAtUtc) : null
  const validStart = eventStart && !Number.isNaN(eventStart.getTime()) ? eventStart : null

  return (
    <section className="card" aria-labelledby="event-parking-title">
      <h2 id="event-parking-title">Parkings in de buurt</h2>
      <p className="small muted">Binnen 800 m in vogelvlucht van de gevonden evenementlocatie; de werkelijke wandelafstand kan langer zijn.</p>
      {event.isOnline ? <p>Dit evenement is online.</p> : locationState === 'loading' ? <ListSkeleton rows={2} label="Locatie zoeken…" /> : locationState === 'missing' ? (
        <p>De locatie kon niet worden bepaald. Parkings in de buurt zijn daardoor niet beschikbaar.</p>
      ) : loading ? <ListSkeleton rows={3} label="Parkings laden…" /> : parkingError ? <p className="banner" role="alert">Parkings konden niet worden geladen: {parkingError}</p> : (
        <>
          <label className="row small" style={{ gap: 8 }}>
            Parkeerduur (zelf kiezen; de eindtijd van het evenement is niet bekend)
            <select className="select" value={hours} onChange={(e) => setHours(Number(e.target.value))}>
              {Array.from({ length: 24 }, (_, i) => <option value={i + 1} key={i}>{i + 1} uur</option>)}
            </select>
          </label>
          <p className="small muted">{validStart ? `Prijsindicatie vanaf ${validStart.toLocaleString('nl-BE', { timeZone: 'Europe/Brussels' })}.` : 'Geen begintijd bekend: prijsindicatie vanaf nu.'} Controleer het tarief bij de uitbater.</p>
          {rateError && <p className="banner" role="alert">Stadstarieven konden niet worden geladen.</p>}
          <FavoriteMessage signedIn={favorites.signedIn} error={favorites.error} />
          {nearby.length === 0 ? <p>Geen openbare autoparkings binnen 800 m gevonden.</p> : (
            <div ref={listRef} style={{ display: 'grid', gap: 12 }}>
              {nearby.map(({ parking, distance }) => (
                <div key={parking.slug} data-reveal className="card" style={{ padding: 12, margin: 0 }}>
                  <div className="row" style={{ justifyContent: 'space-between', gap: 8, flexWrap: 'wrap' }}>
                    <strong><Link to={`/parking/${encodeURIComponent(parking.slug)}`}>{parking.name}</Link></strong>
                    {favorites.signedIn && <FavoriteButton slug={parking.slug} favorite={favorites.favorites.includes(parking.slug)} busy={favorites.busy} onToggle={(slug) => void favorites.toggle(slug)} />}
                  </div>
                  <p className="small">{Math.round(distance)} m in vogelvlucht · {availability(parking)}</p>
                  <div className="small">{parking.manualRate ? (
                    <>Prijs voor de gekozen duur niet berekend. <ManualRateInfo rate={parking.manualRate} /></>
                  ) : parking.isFree === true ? 'Gratis' : rates?.[parking.slug] ? (
                    <>Indicatie voor {hours} uur: <strong>≈ € {estimateCost(rates[parking.slug]!, validStart ?? new Date(), hours).toLocaleString('nl-BE', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}</strong></>
                  ) : rates ? 'Tarief onbekend; raadpleeg de uitbater.' : rateError ? 'Tarief niet beschikbaar.' : 'Tarief laden…'}</div>
                  <a className="btn" style={{ marginTop: 8 }} href={`https://www.openstreetmap.org/directions?to=${parking.lat}%2C${parking.lon}`} target="_blank" rel="noreferrer noopener">Navigeer naar parking ↗</a>
                </div>
              ))}
            </div>
          )}
        </>
      )}
    </section>
  )
}

function availability(parking: Parking): string {
  const status = parking.status
  if (!status) return 'Geen live bezetting'
  if (status.temporarilyClosed || !status.isOpen) return `Gesloten${status.isStale ? ' (oude meting)' : ''}`
  if (status.available == null) return 'Beschikbaarheid onbekend'
  return `${status.available} plaatsen vrij${status.isStale ? ' (oude meting)' : ''} · gemeten ${new Date(status.measuredAtUtc).toLocaleString('nl-BE')}`
}
