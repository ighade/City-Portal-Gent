import type { CSSProperties } from 'react'

interface BoneProps {
  width?: number | string
  height?: number | string
  radius?: number | string
  className?: string
  style?: CSSProperties
}

/** Eén grijs blokje dat flikkert; alles hieronder is daaruit opgebouwd. */
export function Bone({ width, height, radius, className = '', style }: BoneProps) {
  return <span className={`bone ${className}`} style={{ width, height, borderRadius: radius, ...style }} aria-hidden="true" />
}

function Lines({ rows = 3, last = '60%' }: { rows?: number; last?: string }) {
  return (
    <div className="bone-stack">
      {Array.from({ length: rows }, (_, i) => <Bone key={i} className="bone-line" width={i === rows - 1 ? last : '100%'} />)}
    </div>
  )
}

/** Omhult een skeleton zodat schermlezers "bezig met laden" horen in plaats van lege vlakken. */
export function SkeletonRegion({ label = 'Laden…', children, className = '' }: { label?: string; children: React.ReactNode; className?: string }) {
  return (
    <div className={className} role="status" aria-busy="true" aria-live="polite">
      <span className="sr-only">{label}</span>
      {children}
    </div>
  )
}

export function EventCardSkeleton({ featured = false }: { featured?: boolean }) {
  return (
    <div className={`card event-card bone-card${featured ? ' event-card-featured' : ''}`} aria-hidden="true">
      <div className="event-cover"><Bone className="bone-fill" radius={0} /></div>
      <div className="event-body">
        <Bone className="bone-line" height={18} width="85%" />
        <Bone className="bone-line" width="55%" />
        <Bone className="bone-line" width="45%" />
        <div className="bone-row">
          <Bone className="bone-pill" width={64} />
          <Bone className="bone-pill" width={52} />
        </div>
      </div>
    </div>
  )
}

export function EventGridSkeleton({ count = 6 }: { count?: number }) {
  return (
    <SkeletonRegion label="Evenementen laden…">
      <div className="event-grid">
        {Array.from({ length: count }, (_, i) => <EventCardSkeleton key={i} featured={i === 0} />)}
      </div>
    </SkeletonRegion>
  )
}

export function EventDetailSkeleton() {
  return (
    <SkeletonRegion label="Evenement laden…">
      <Bone className="bone-line" width={140} style={{ marginBottom: 14 }} />
      <div className="event-detail card bone-card">
        <div className="event-hero"><Bone className="bone-fill" height={300} radius={0} /></div>
        <div className="event-detail-grid">
          <div className="event-detail-main">
            <Bone className="bone-line" height={20} width="40%" style={{ marginBottom: 16 }} />
            <Lines rows={6} />
          </div>
          <div className="event-side">
            <div className="bone-stack">
              {[0, 1, 2, 3].map((i) => (
                <div key={i} className="bone-stack" style={{ gap: 6 }}>
                  <Bone className="bone-line" width={70} height={10} />
                  <Bone className="bone-line" width="80%" />
                </div>
              ))}
            </div>
            <Bone height={40} radius={10} style={{ display: 'block', marginTop: 20 }} />
          </div>
        </div>
      </div>
      <div className="card bone-card" style={{ marginTop: 16 }}>
        <Bone className="bone-line" height={20} width="30%" style={{ marginBottom: 14 }} />
        <Lines rows={2} />
      </div>
    </SkeletonRegion>
  )
}

export function ParkingDetailSkeleton() {
  return (
    <SkeletonRegion label="Parking laden…">
      <div className="page-head">
        <div style={{ flex: 1 }}>
          <Bone className="bone-line" width={150} style={{ marginBottom: 12 }} />
          <Bone className="bone-line" height={30} width="min(360px, 70%)" />
          <Bone className="bone-line" width="min(260px, 50%)" style={{ marginTop: 12 }} />
        </div>
      </div>
      <div className="card bone-card">
        <Bone height={14} radius={999} style={{ display: 'block', marginBottom: 18 }} />
        <div className="facts">
          {[0, 1, 2, 3].map((i) => (
            <div key={i} className="bone-stack" style={{ gap: 6 }}>
              <Bone className="bone-line" width={70} height={10} />
              <Bone className="bone-line" width="75%" />
            </div>
          ))}
        </div>
        <div className="bone-row">
          <Bone height={36} width={130} radius={10} />
          <Bone height={36} width={110} radius={10} />
        </div>
      </div>
      <div className="card bone-card">
        <Bone className="bone-line" height={20} width="45%" style={{ marginBottom: 14 }} />
        <Bone height={220} radius={10} style={{ display: 'block' }} />
      </div>
    </SkeletonRegion>
  )
}

/** Een kaart met titel en regels tekst; voor losse blokken waarvan we de inhoud nog niet kennen. */
export function CardSkeleton({ rows = 3, label }: { rows?: number; label?: string }) {
  return (
    <SkeletonRegion label={label} className="card bone-card">
      <Bone className="bone-line" height={20} width="35%" style={{ marginBottom: 14 }} />
      <Lines rows={rows} />
    </SkeletonRegion>
  )
}

export function TableSkeleton({ rows = 6, columns = 4, label = 'Tabel laden…' }: { rows?: number; columns?: number; label?: string }) {
  return (
    <SkeletonRegion label={label}>
      <div className="bone-table">
        {Array.from({ length: rows + 1 }, (_, r) => (
          <div key={r} className="bone-table-row" style={{ gridTemplateColumns: `repeat(${columns}, 1fr)` }}>
            {Array.from({ length: columns }, (_, c) => <Bone key={c} className="bone-line" height={r === 0 ? 10 : 14} width={r === 0 ? '50%' : `${60 + ((r * 7 + c * 13) % 35)}%`} />)}
          </div>
        ))}
      </div>
    </SkeletonRegion>
  )
}

/** Rijen met een bolletje en twee regels: vertrektijden, laadpalen, deelfietsen. */
export function ListSkeleton({ rows = 3, label = 'Laden…' }: { rows?: number; label?: string }) {
  return (
    <SkeletonRegion label={label} className="bone-stack" >
      {Array.from({ length: rows }, (_, i) => (
        <div key={i} className="bone-item">
          <Bone width={34} height={34} radius={10} />
          <div className="bone-stack" style={{ flex: 1, gap: 6 }}>
            <Bone className="bone-line" width="70%" />
            <Bone className="bone-line" width="40%" height={10} />
          </div>
        </div>
      ))}
    </SkeletonRegion>
  )
}

/** Een rij kaartjes met een groot cijfer, zoals de tellers in beheer. */
export function StatsSkeleton({ count = 6 }: { count?: number }) {
  return (
    <SkeletonRegion label="Cijfers laden…" className="admin-zones">
      {Array.from({ length: count }, (_, i) => (
        <div key={i} className="admin-field">
          <Bone className="bone-line" width="60%" height={11} />
          <Bone className="bone-line" width={40} height={22} />
        </div>
      ))}
    </SkeletonRegion>
  )
}

/** Vervangt de "Even geduld…" van een hele pagina. */
export function PageSkeleton({ label = 'Pagina laden…' }: { label?: string }) {
  return (
    <SkeletonRegion label={label}>
      <div className="page-head">
        <div style={{ flex: 1 }}>
          <Bone className="bone-line" height={30} width="min(340px, 70%)" />
          <Bone className="bone-line" width="min(480px, 90%)" style={{ marginTop: 12 }} />
        </div>
      </div>
      <div className="card bone-card"><Lines rows={4} /></div>
      <div className="card bone-card"><Lines rows={3} /></div>
    </SkeletonRegion>
  )
}
