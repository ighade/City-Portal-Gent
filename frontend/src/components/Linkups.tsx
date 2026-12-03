import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { api, ApiError } from '../api'
import type { ChatConversation, Linkup } from '../types'

const message = (err: unknown) => (err instanceof ApiError || err instanceof Error ? err.message : 'Er ging iets mis.')

/** Een plek voor een linkup. Zonder coördinaten zoeken we ze op via `search` (of de naam); zonder chat kiest de gebruiker er een. */
export interface LinkupPlace {
  placeName: string
  lat?: number
  lon?: number
  search?: string | null
  eventId?: string | null
  conversationId?: string | null
}

const chatName = (c: ChatConversation) => c.groupName || c.directChatFriend?.username || 'Direct bericht'

/** Een linkup is altijd voor nu: plek (en chat) bevestigen en de anderen krijgen meteen de aanvraag. */
export function LinkupDialog({ place, onClose, onCreated }: {
  place: LinkupPlace
  onClose: () => void
  onCreated: (linkup: Linkup) => void
}) {
  const [placeName, setPlaceName] = useState(place.placeName)
  const [chats, setChats] = useState<ChatConversation[] | null>(null)
  const [chatId, setChatId] = useState(place.conversationId ?? '')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const needsChat = !place.conversationId

  useEffect(() => {
    if (!needsChat) return
    let cancelled = false
    api.friends.chats.list()
      .then((list) => {
        if (cancelled) return
        setChats(list)
        setChatId((current) => current || list[0]?.id || '')
      })
      .catch((err) => { if (!cancelled) setError(message(err)) })
    return () => { cancelled = true }
  }, [needsChat])

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      const spot = place.lat !== undefined && place.lon !== undefined
        ? { lat: place.lat, lon: place.lon }
        : await api.placeByName(place.search || placeName.trim())
      const linkup = await api.friends.linkups.create(chatId, {
        placeName: placeName.trim(),
        lat: spot.lat,
        lon: spot.lon,
        eventId: place.eventId ?? null,
      })
      onCreated(linkup)
    } catch (err) {
      setError(message(err))
      setBusy(false)
    }
  }

  return (
    <div className="modal-overlay">
      <form className="modal-content" onSubmit={submit}>
        <h3>Linkup starten</h3>
        <div className="form-group">
          <label htmlFor="linkup-place">Plek{place.eventId ? ' (evenement)' : ''}</label>
          <input id="linkup-place" className="input" value={placeName} onChange={(e) => setPlaceName(e.target.value)} maxLength={200} required />
        </div>
        {needsChat && (
          <div className="form-group">
            <label htmlFor="linkup-chat">Met wie</label>
            {chats && chats.length === 0
              ? <p className="muted" style={{ fontSize: 13 }}>Je hebt nog geen chats. <Link to="/vrienden">Start er een bij Vrienden</Link>.</p>
              : (
                <select id="linkup-chat" className="input" value={chatId} onChange={(e) => setChatId(e.target.value)} disabled={!chats} required>
                  {(chats ?? []).map((c) => <option key={c.id} value={c.id}>{chatName(c)}</option>)}
                </select>
              )}
          </div>
        )}
        <p className="muted" style={{ fontSize: 13 }}>
          De linkup start nu. Iedereen in de chat krijgt de aanvraag en kiest zelf of en hoe hij komt; je ziet wanneer iedereen er is.
        </p>
        {error && <div className="error-banner">{error}</div>}
        <div className="form-buttons">
          <button type="button" className="btn" onClick={onClose}>Annuleren</button>
          <button type="submit" className="btn btn-primary" disabled={busy || !placeName.trim() || !chatId}>Linkup starten</button>
        </div>
      </form>
    </div>
  )
}

/** Knop om vanaf eender welke plek (evenement, parking, bestemming) een linkup te starten; daarna open je de linkup in de chat. */
export function LinkupButton({ place, className = 'btn', children = 'Linkup' }: { place: LinkupPlace; className?: string; children?: string }) {
  const [open, setOpen] = useState(false)
  const navigate = useNavigate()
  return (
    <>
      <button type="button" className={className} onClick={() => setOpen(true)} title="Spreek hier nu af met vrienden uit een chat">{children}</button>
      {open && (
        <LinkupDialog
          place={place}
          onClose={() => setOpen(false)}
          onCreated={(l) => navigate('/vrienden', { state: { openLinkup: { conversationId: l.conversationId, linkupId: l.id } } })}
        />
      )}
    </>
  )
}
