import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { api, ApiError } from '../api'

export function ResetPassword() {
  const [token] = useState(() => new URLSearchParams(window.location.search).get('token') ?? '')
  const [password, setPassword] = useState('')
  const [repeat, setRepeat] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [done, setDone] = useState(false)

  // Het token hoort niet in de geschiedenis of de adresbalk te blijven staan.
  useEffect(() => {
    if (token) window.history.replaceState(null, '', window.location.pathname)
  }, [token])

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (password !== repeat) {
      setError('De twee wachtwoorden zijn niet gelijk.')
      return
    }
    setBusy(true)
    setError(null)
    try {
      await api.friends.resetPassword(token, password)
      setDone(true)
    } catch (err) {
      setError(err instanceof ApiError || err instanceof Error ? err.message : 'Er ging iets mis.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="card auth-card">
      <h1>Nieuw wachtwoord</h1>
      {done ? (
        <>
          <div className="banner banner-ok" role="status">Je wachtwoord is aangepast. Je kunt nu aanmelden.</div>
          <Link className="btn btn-primary" to="/vrienden">Naar aanmelden</Link>
        </>
      ) : !token ? (
        <>
          <div className="banner" role="alert">Deze link is ongeldig of verlopen.</div>
          <Link className="btn btn-sm" to="/vrienden">Een nieuwe link aanvragen</Link>
        </>
      ) : (
        <form onSubmit={submit} className="auth-form">
          <label>
            Nieuw wachtwoord
            <input className="input" type="password" value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="new-password" required minLength={8} maxLength={200} />
          </label>
          <label>
            Herhaal wachtwoord
            <input className="input" type="password" value={repeat} onChange={(e) => setRepeat(e.target.value)} autoComplete="new-password" required minLength={8} maxLength={200} />
          </label>
          {error && <div className="banner" role="alert">{error}</div>}
          <button className="btn btn-primary" disabled={busy}>Wachtwoord opslaan</button>
        </form>
      )}
    </div>
  )
}
