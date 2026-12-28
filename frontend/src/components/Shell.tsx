import { useLayoutEffect, useRef } from 'react'
import { NavLink, Outlet, useLocation } from 'react-router-dom'
import { gsap } from 'gsap'
import { useApp } from '../context/AppContext'
import { fadeInPage, prefersReducedMotion } from '../hooks/useReveal'
import { Assistant } from './Assistant'

export function Shell() {
  const { meta, refreshedAt, theme, toggleTheme, error, isAdmin } = useApp()
  const { pathname } = useLocation()
  const topbarRef = useRef<HTMLElement>(null)
  const pageRef = useRef<HTMLElement>(null)
  const firstPage = useRef(true)

  // De balk schuift één keer in bij het openen van de site.
  useLayoutEffect(() => {
    if (prefersReducedMotion() || !topbarRef.current) return
    const items = topbarRef.current.querySelectorAll('.brand, .nav a, .topbar-right > *')
    gsap.from(topbarRef.current, { yPercent: -100, duration: 0.5, ease: 'power3.out', clearProps: 'transform' })
    gsap.from(items, { autoAlpha: 0, y: -8, duration: 0.45, delay: 0.15, stagger: 0.05, ease: 'power2.out', clearProps: 'opacity,visibility,transform' })
  }, [])

  // Elke routewissel laat de nieuwe pagina zacht binnenkomen; de eerste laadt de pagina zelf in.
  useLayoutEffect(() => {
    if (firstPage.current) { firstPage.current = false; return }
    fadeInPage(pageRef.current)
  }, [pathname])

  return (
    <div className="shell">
      <header className="topbar" ref={topbarRef}>
        <div className="topbar-inner">
          <NavLink to="/events" className="brand">
            <span className="brand-mark" aria-hidden="true">
              C
            </span>
            <span>
              City Portal Gent
              <small>Zoek evenementen en kies waar je naartoe gaat.</small>
            </span>
          </NavLink>
          <nav className="nav">
            <NavLink to="/route">Route</NavLink>
            <NavLink to="/events">Events</NavLink>
            <NavLink to="/vrienden">Vrienden</NavLink>
            <NavLink to="/over">Over</NavLink>
            {isAdmin && <NavLink to="/beheer">Beheer</NavLink>}
          </nav>
          <div className="topbar-right">
            {refreshedAt && (
              <span className="small muted desktop-only" title={`Scherm bijgewerkt om ${refreshedAt.toLocaleTimeString('nl-BE')}`}>
                {meta?.lastSyncOk === false ? 'bron hapert' : 'live'}
                <span className={`beacon ${meta?.lastSyncOk === false ? 'beacon-off' : ''}`} aria-hidden="true" />
              </span>
            )}
            <button className="btn btn-ghost" onClick={toggleTheme} title="Licht of donker" aria-label="Licht of donker">
              {theme === 'dark' ? '☀' : '☾'}
            </button>
          </div>
        </div>
      </header>

      <main className="main" ref={pageRef}>
        {error && (
          <div className="banner" role="alert">
            De gegevens konden niet opgehaald worden: {error}. Wat hieronder staat, is de laatste stand
            die dit scherm kreeg.
          </div>
        )}
        <Outlet />
      </main>

      <footer className="footer">
        Gegevens: <a href="https://data.stad.gent">Stad Gent — Open Data</a>, onder een open licentie ·
        kaart: <a href="https://www.vlaanderen.be/digitaal-vlaanderen">Digitaal Vlaanderen (GRB)</a> ·
        oorspronkelijk een graduaatsproef van Asilhan Tavukcu (HoGent, 2025)
      </footer>

      <Assistant />
    </div>
  )
}
