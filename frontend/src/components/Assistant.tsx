import { useEffect, useRef, useState } from 'react'
import type { FormEvent, KeyboardEvent } from 'react'
import { useLocation, useNavigate } from 'react-router-dom'
import { api, ApiError } from '../api'
import type { AssistantAction, AssistantCard, AssistantMessage } from '../types'
import { AssistantCards } from './AssistantCards'
import { AssistantRichText } from './AssistantRichText'
import './Assistant.css'

interface Line extends AssistantMessage {
  /** Foutmeldingen staan in het gesprek maar gaan niet mee naar het model. */
  error?: boolean
  cards?: AssistantCard[]
}

const STORAGE_KEY = 'parkinggent-assistant'

const GREETING: Line = {
  role: 'assistant',
  content:
    'Dag! Ik ben de assistent van City Portal Gent. Ik zoek evenementen voor je op, toon de bezetting en tarieven van parkings, plan routes en open pagina’s of kaartopties voor je.',
}

const SUGGESTIONS = [
  'Welke evenementen zijn er dit weekend?',
  'In welke parking is nog plaats?',
  'Plan een route naar Gent-Sint-Pieters',
  'Zet de lage-emissiezone aan op de kaart',
]

function load(): Line[] {
  try {
    const raw = sessionStorage.getItem(STORAGE_KEY)
    const parsed = raw ? (JSON.parse(raw) as Line[]) : null
    if (Array.isArray(parsed) && parsed.length > 0) return parsed
  } catch {
    // Geen opslag of onleesbaar: dan begint het gesprek opnieuw.
  }
  return [GREETING]
}

export function Assistant() {
  const navigate = useNavigate()
  const location = useLocation()
  const [open, setOpen] = useState(false)
  const [lines, setLines] = useState<Line[]>(load)
  const [text, setText] = useState('')
  const [busy, setBusy] = useState(false)
  const bottom = useRef<HTMLDivElement>(null)
  const input = useRef<HTMLTextAreaElement>(null)
  const openRef = useRef(false)
  openRef.current = open

  useEffect(() => {
    try {
      const greetingOnly =
        lines.length === 1 && lines[0].role === 'assistant' && lines[0].content === GREETING.content && !lines[0].error
      if (greetingOnly) sessionStorage.removeItem(STORAGE_KEY)
      else sessionStorage.setItem(STORAGE_KEY, JSON.stringify(lines.slice(-40)))
    } catch {
      // Een privévenster mag het gesprek niet breken.
    }
  }, [lines])

  useEffect(() => {
    if (open) bottom.current?.scrollIntoView({ block: 'end' })
  }, [lines, busy, open])

  useEffect(() => {
    if (open) input.current?.focus()
  }, [open])

  function run(actions: AssistantAction[]) {
    for (const a of actions) {
      if (a.type === 'navigate' && a.path) navigate(a.path)
      else if (a.type === 'route') navigate('/route', { state: { assistant: a } })
    }
  }

  async function send(raw: string) {
    const content = raw.trim()
    if (!content || busy) return
    const next: Line[] = [...lines, { role: 'user', content }]
    setLines(next)
    setText('')
    setBusy(true)
    try {
      const history = next.filter((l) => !l.error).map(({ role, content }) => ({ role, content }))
      const parkingSlug = /^\/parking\/([a-z0-9-]+)\/?$/i.exec(location.pathname)?.[1]
      const result = await api.assistant.chat(history, parkingSlug)
      setLines((l) => [...l, { role: 'assistant', content: result.reply, cards: result.cards }])
      // Is het paneel intussen gesloten, dan blijft het antwoord bewaard maar springt het scherm niet mee.
      if (openRef.current) run(result.actions)
    } catch (e) {
      const message =
        e instanceof ApiError && e.status === 429
          ? 'Je stelt vragen sneller dan ik kan volgen. Wacht even en probeer het opnieuw.'
          : e instanceof Error && e.message
            ? e.message
            : 'Er ging iets mis. Probeer het opnieuw.'
      setLines((l) => [...l, { role: 'assistant', content: message, error: true }])
    } finally {
      setBusy(false)
    }
  }

  function onSubmit(e: FormEvent) {
    e.preventDefault()
    void send(text)
  }

  function onKeyDown(e: KeyboardEvent<HTMLTextAreaElement>) {
    if (e.key === 'Enter' && !e.shiftKey) {
      e.preventDefault()
      void send(text)
    }
  }

  function reset() {
    if (busy) return
    setLines([GREETING])
    setText('')
  }

  // Sluiten verbergt alleen het paneel: het gesprek blijft bewaard tot "Nieuw gesprek".
  function closeChat() {
    setOpen(false)
  }

  const fresh = lines.length === 1

  return (
    <>
      {open && (
        <section className="assistant-panel" role="dialog" aria-label="Assistent">
          <header className="assistant-head">
            <strong>Assistent</strong>
            <span className="assistant-head-actions">
              <button type="button" className="assistant-icon" onClick={reset} disabled={busy} title="Nieuw gesprek" aria-label="Nieuw gesprek">
                ↺
              </button>
              <button type="button" className="assistant-icon" onClick={closeChat} title="Sluiten" aria-label="Sluiten">
                ✕
              </button>
            </span>
          </header>

          <div className="assistant-log" aria-live="polite">
            {lines.map((l, i) => (
              <div key={i} className={`assistant-msg assistant-${l.role}${l.error ? ' assistant-error' : ''}`}>
                {l.role === 'assistant' && !l.error ? <AssistantRichText content={l.content} /> : l.content}
                {!!l.cards?.length && <AssistantCards cards={l.cards} />}
              </div>
            ))}
            {busy && <div className="assistant-msg assistant-assistant assistant-typing">De assistent denkt na…</div>}
            {fresh && !busy && (
              <div className="assistant-suggestions">
                {SUGGESTIONS.map((s) => (
                  <button type="button" key={s} className="assistant-chip" onClick={() => void send(s)}>
                    {s}
                  </button>
                ))}
              </div>
            )}
            <div ref={bottom} />
          </div>

          <form className="assistant-form" onSubmit={onSubmit}>
            <textarea
              ref={input}
              className="input"
              rows={1}
              maxLength={2000}
              value={text}
              onChange={(e) => setText(e.target.value)}
              onKeyDown={onKeyDown}
              placeholder="Stel een vraag…"
              aria-label="Je vraag"
            />
            <button type="submit" className="btn btn-primary" disabled={busy || !text.trim()}>
              Stuur
            </button>
          </form>
        </section>
      )}

      <button
        type="button"
        className="assistant-bubble"
        onClick={() => (open ? closeChat() : setOpen(true))}
        aria-label={open ? 'Assistent sluiten' : 'Assistent openen'}
        aria-expanded={open}
      >
        <svg viewBox="0 0 24 24" width="26" height="26" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
          {open ? <path d="M6 6l12 12M18 6L6 18" /> : <path d="M21 12a8 8 0 0 1-11.6 7.1L4 20l1-4.6A8 8 0 1 1 21 12ZM8.5 12h.01M12 12h.01M15.5 12h.01" />}
        </svg>
      </button>
    </>
  )
}
