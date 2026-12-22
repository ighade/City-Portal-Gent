import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { api, ApiError } from '../api'

export function useFavoriteParkings() {
  const [favorites, setFavorites] = useState<string[]>([])
  const [signedIn, setSignedIn] = useState<boolean | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    let active = true
    api.friends.favoriteParkings().then((items) => {
      if (active) { setFavorites(items); setSignedIn(true) }
    }).catch((err: unknown) => {
      if (!active) return
      if (err instanceof ApiError && err.status === 401) setSignedIn(false)
      else setError('Favorieten konden niet worden geladen. Vernieuw de pagina om opnieuw te proberen.')
    })
    return () => { active = false }
  }, [])

  async function toggle(slug: string) {
    const on = !favorites.includes(slug)
    setBusy(true)
    setError(null)
    try {
      await api.friends.favoriteParking(slug, on)
      setFavorites((current) => on ? [...current, slug] : current.filter((s) => s !== slug))
    } catch (err) {
      if (err instanceof ApiError && err.status === 401) setSignedIn(false)
      else setError(err instanceof Error ? err.message : 'Favoriet kon niet worden opgeslagen.')
    } finally {
      setBusy(false)
    }
  }

  return { favorites, signedIn, error, busy, toggle }
}

export function FavoriteButton({ slug, favorite, busy, onToggle }: {
  slug: string
  favorite: boolean
  busy: boolean
  onToggle: (slug: string) => void
}) {
  return <button type="button" className="btn" disabled={busy} aria-pressed={favorite} onClick={() => onToggle(slug)}>
    {favorite ? '★ Favoriet' : '☆ Maak favoriet'}
  </button>
}

export function FavoriteMessage({ signedIn, error }: { signedIn: boolean | null; error: string | null }) {
  return <>
    {signedIn === false && <p className="small muted"><Link to="/vrienden">Meld je aan</Link> om favoriete parkings te bewaren.</p>}
    {error && <p className="banner" role="alert">{error}</p>}
  </>
}
