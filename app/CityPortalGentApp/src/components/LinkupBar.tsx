import * as Location from 'expo-location'
import { useRouter } from 'expo-router'
import { useCallback, useEffect, useRef, useState } from 'react'
import { Modal, Pressable, ScrollView, View } from 'react-native'
import { useSafeAreaInsets } from 'react-native-safe-area-context'

import { errorMessage } from '@/components/AuthForm'
import { LinkupRoutes } from '@/components/LinkupRoutes'
import { Banner, Btn, Txt } from '@/components/ui'
import { Radius } from '@/constants/theme'
import { usePalette } from '@/context/ThemeContext'
import { api } from '@/lib/api'
import { ARRIVED_METERS, MODE_LABEL, headline, inMinutes, rank, summarize, time } from '@/lib/linkup'
import { distanceMeters } from '@/lib/rentalBikes'
import type { FriendMe, Linkup, LinkupParticipant } from '@/lib/types'

const LIST_POLL_MS = 10_000
const POSITION_CHECK_MS = 30_000

function useNow(everyMs = 30_000): number {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const t = setInterval(() => setNow(Date.now()), everyMs)
    return () => clearInterval(t)
  }, [everyMs])
  return now
}

/** Wie wanneer aankomt, gesorteerd van eerst naar laatst. */
function ArrivalBoard({ participants, meId, now }: { participants: LinkupParticipant[]; meId: string; now: number }) {
  const p = usePalette()
  const rows = [...participants].sort((a, b) => {
    const [ra, ta] = rank(a)
    const [rb, tb] = rank(b)
    return ra - rb || ta - tb || a.username.localeCompare(b.username)
  })
  return (
    <View style={{ gap: 6 }}>
      {rows.map((x) => {
        const eta = x.etaAtUtc ? new Date(x.etaAtUtc).getTime() : null
        let when: string
        let muted = false
        if (x.arrivedAtUtc) when = `er sinds ${time(x.arrivedAtUtc)}`
        else if (x.status === 'declined') { when = 'komt niet'; muted = true }
        else if (x.status === 'pending') { when = 'nog geen antwoord'; muted = true }
        else if (eta !== null) when = `${time(eta)} · ${inMinutes(eta, now)}`
        else { when = 'komt · nog geen route'; muted = true }
        const how = !x.arrivedAtUtc && x.status === 'accepted' && x.mode ? MODE_LABEL[x.mode] : null
        const calculated = !x.arrivedAtUtc && x.etaComputedAtUtc ? `berekend om ${time(x.etaComputedAtUtc)}` : null
        const sub = [how, x.parkingName ? `parkeren: ${x.parkingName}` : null, calculated].filter(Boolean).join(' · ')
        return (
          <View
            key={x.userId}
            style={{
              padding: 10, borderRadius: Radius.sm, borderWidth: 1,
              borderColor: x.arrivedAtUtc ? p.ok : p.border,
              backgroundColor: x.arrivedAtUtc ? p.surface3 : p.surface2,
              opacity: muted ? 0.75 : 1,
            }}>
            <View style={{ flexDirection: 'row', justifyContent: 'space-between', gap: 8 }}>
              <Txt variant="strong" style={{ flexShrink: 1 }}>{`${x.username}${x.userId === meId ? ' (jij)' : ''}`}</Txt>
              <Txt variant="small" style={{ flexShrink: 1, textAlign: 'right' }}>{when}</Txt>
            </View>
            {sub !== '' && <Txt variant="smallMuted">{sub}</Txt>}
          </View>
        )
      })}
    </View>
  )
}

/** Het volledige scherm van één linkup: wie wanneer aankomt, je antwoord en de kaart met routes. */
function LinkupSheet({ linkup, me, onClose, onChanged }: { linkup: Linkup; me: FriendMe; onClose: () => void; onChanged: () => void }) {
  const p = usePalette()
  const router = useRouter()
  const insets = useSafeAreaInsets()
  const now = useNow()
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const mine = linkup.participants.find((x) => x.userId === me.id)
  const status = mine?.status ?? 'pending'
  const arrived = mine?.arrivedAtUtc != null
  const creator = linkup.participants.find((x) => x.userId === linkup.createdByUserId)
  const summary = summarize(linkup.participants)

  async function run(action: () => Promise<void>, closeAfter = false) {
    setBusy(true)
    setError(null)
    try {
      await action()
      onChanged()
      if (closeAfter) onClose()
    } catch (err) {
      setError(errorMessage(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal animationType="slide" onRequestClose={onClose} statusBarTranslucent navigationBarTranslucent>
      <View style={{ flex: 1, backgroundColor: p.bg, paddingTop: insets.top }}>
        <View style={{ flexDirection: 'row', alignItems: 'center', gap: 10, padding: 14, borderBottomWidth: 1, borderBottomColor: p.border, backgroundColor: p.surface }}>
          <View style={{ flex: 1 }}>
            <Txt variant="h2">{`📍 ${linkup.placeName}`}</Txt>
            <Txt variant="smallMuted">{`Gestart om ${time(linkup.createdAtUtc)}${creator ? ` door ${creator.username}` : ''}`}</Txt>
            {linkup.eventId && (
              <Txt variant="small" style={{ color: p.brand }} onPress={() => { onClose(); router.push({ pathname: '/events/[id]', params: { id: linkup.eventId! } }) }}>
                Bekijk het evenement
              </Txt>
            )}
          </View>
          <Btn size="sm" label="Sluiten" onPress={onClose} />
        </View>

        <ScrollView contentContainerStyle={{ padding: 14, gap: 14, paddingBottom: 24 + insets.bottom }} keyboardShouldPersistTaps="handled">
          <View style={{ gap: 2, padding: 12, borderRadius: Radius.md, borderWidth: 1, borderColor: summary.everyoneThere ? p.ok : p.border, backgroundColor: p.surface }}>
            <Txt variant="strong">{headline(summary, now)}</Txt>
            <Txt variant="smallMuted">
              {`${summary.arrived} van ${summary.coming} aangekomen`}
              {summary.unknown > 0 ? ` · ${summary.unknown} zonder route` : ''}
              {summary.pending > 0 ? ` · ${summary.pending} zonder antwoord` : ''}
            </Txt>
          </View>

          <ArrivalBoard participants={linkup.participants} meId={me.id} now={now} />

          {!arrived && (
            <View style={{ flexDirection: 'row', flexWrap: 'wrap', gap: 8 }}>
              {status === 'pending' && (
                <>
                  <Btn variant="primary" label="Ik kom" disabled={busy} onPress={() => void run(() => api.friends.linkups.respond(linkup.id, 'accepted'))} />
                  <Btn label="Ik kom niet" disabled={busy} onPress={() => void run(() => api.friends.linkups.respond(linkup.id, 'declined'))} />
                </>
              )}
              {status === 'declined' && <Btn label="Toch komen" disabled={busy} onPress={() => void run(() => api.friends.linkups.respond(linkup.id, 'accepted'))} />}
              {status === 'accepted' && <Btn variant="primary" label="Ik ben aangekomen" disabled={busy} onPress={() => void run(() => api.friends.linkups.arrived(linkup.id))} />}
              {linkup.createdByUserId === me.id && (
                <Btn variant="ghost" label="Linkup annuleren" disabled={busy} onPress={() => void run(() => api.friends.linkups.cancel(linkup.id), true)} />
              )}
            </View>
          )}
          {arrived && linkup.createdByUserId === me.id && (
            <View style={{ flexDirection: 'row' }}>
              <Btn variant="ghost" label="Linkup annuleren" disabled={busy} onPress={() => void run(() => api.friends.linkups.cancel(linkup.id), true)} />
            </View>
          )}
          {error && <Banner style={{ marginBottom: 0 }}>{error}</Banner>}

          {status === 'accepted' && !arrived
            ? <LinkupRoutes linkup={linkup} me={me} onSaved={onChanged} />
            : <Txt variant="muted">{arrived ? 'Je bent aangekomen.' : status === 'declined' ? 'Je komt niet.' : 'Antwoord met “Ik kom” om je route te plannen.'}</Txt>}
        </ScrollView>
      </View>
    </Modal>
  )
}

/**
 * De linkups van een chat als compacte regels; een tik opent het volledige scherm.
 * Markeert je ook als aangekomen zodra je binnen 100 m van de plek komt.
 */
export function LinkupBar({ conversationId, me, openId, onOpenChange }: {
  conversationId: string
  me: FriendMe
  openId: string | null
  onOpenChange: (id: string | null) => void
}) {
  const p = usePalette()
  const [linkups, setLinkups] = useState<Linkup[]>([])
  const arriving = useRef(new Set<string>())
  const now = useNow()

  const load = useCallback(async () => {
    try {
      setLinkups(await api.friends.linkups.list(conversationId))
    } catch {
      // de lijst probeert het over tien seconden opnieuw
    }
  }, [conversationId])

  useEffect(() => {
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void load()
    const t = setInterval(() => void load(), LIST_POLL_MS)
    return () => clearInterval(t)
  }, [load])

  const waiting = linkups.filter((l) => {
    const mine = l.participants.find((x) => x.userId === me.id)
    return mine?.status === 'accepted' && !mine.arrivedAtUtc
  })
  const waitingKey = waiting.map((l) => l.id).join()

  useEffect(() => {
    if (waiting.length === 0) return
    let alive = true
    const check = async () => {
      let here: { lat: number; lon: number }
      try {
        const perm = await Location.getForegroundPermissionsAsync()
        if (!perm.granted) return
        const pos = await Location.getCurrentPositionAsync({ accuracy: Location.Accuracy.Balanced })
        here = { lat: pos.coords.latitude, lon: pos.coords.longitude }
      } catch {
        return
      }
      for (const l of waiting) {
        if (!alive || arriving.current.has(l.id) || distanceMeters(here, l) > ARRIVED_METERS) continue
        arriving.current.add(l.id)
        try {
          await api.friends.linkups.arrived(l.id)
          await load()
        } catch {
          arriving.current.delete(l.id)
        }
      }
    }
    void check()
    const t = setInterval(() => void check(), POSITION_CHECK_MS)
    return () => {
      alive = false
      clearInterval(t)
    }
    // `waiting` volgt uit `waitingKey`; de lijst zelf verandert bij elke verversing.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [waitingKey, load])

  const open = linkups.find((l) => l.id === openId) ?? null
  const close = useCallback(() => onOpenChange(null), [onOpenChange])

  return (
    <>
      {linkups.length > 0 && (
        <View style={{ borderBottomWidth: 1, borderBottomColor: p.border, backgroundColor: p.surface, paddingHorizontal: 12, paddingVertical: 6, gap: 6 }}>
          {linkups.map((l) => (
            <Pressable
              key={l.id}
              accessibilityRole="button"
              onPress={() => onOpenChange(l.id)}
              style={{ flexDirection: 'row', alignItems: 'center', gap: 8, padding: 8, borderRadius: Radius.sm, backgroundColor: p.brandSoft }}>
              <View style={{ flex: 1 }}>
                <Txt variant="strong" numberOfLines={1}>{`📍 ${l.placeName}`}</Txt>
                <Txt variant="smallMuted" numberOfLines={2}>{headline(summarize(l.participants), now)}</Txt>
              </View>
              <Txt variant="small" style={{ color: p.brand, fontWeight: '700' }}>Bekijk ›</Txt>
            </Pressable>
          ))}
        </View>
      )}
      {open && <LinkupSheet linkup={open} me={me} onClose={close} onChanged={() => void load()} />}
    </>
  )
}
