import { useRouter } from 'expo-router'
import { useEffect, useState } from 'react'
import { Pressable, View } from 'react-native'

import { errorMessage } from '@/components/AuthForm'
import { chatTitle } from '@/components/ChatList'
import { Dialog } from '@/components/Dialog'
import { Banner, Btn, Input, Label, Txt } from '@/components/ui'
import { Radius } from '@/constants/theme'
import { usePalette } from '@/context/ThemeContext'
import { api } from '@/lib/api'
import type { ChatConversation, Linkup } from '@/lib/types'

/** Een plek voor een linkup. Zonder coördinaten zoeken we ze op via `search` (of de naam); zonder chat kiest de gebruiker er een. */
export interface LinkupPlace {
  placeName: string
  lat?: number
  lon?: number
  search?: string | null
  eventId?: string | null
  conversationId?: string | null
}

/** Een linkup is altijd voor nu: plek (en chat) bevestigen en de anderen krijgen meteen de aanvraag. */
export function LinkupDialog({ place, onClose, onCreated }: {
  place: LinkupPlace
  onClose: () => void
  onCreated: (linkup: Linkup) => void
}) {
  const p = usePalette()
  const router = useRouter()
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
      .catch((err: unknown) => { if (!cancelled) setError(errorMessage(err)) })
    return () => { cancelled = true }
  }, [needsChat])

  async function submit() {
    setBusy(true)
    setError(null)
    try {
      const spot = place.lat !== undefined && place.lon !== undefined
        ? { lat: place.lat, lon: place.lon }
        : await api.placeByName(place.search || placeName.trim())
      onCreated(await api.friends.linkups.create(chatId, {
        placeName: placeName.trim(),
        lat: spot.lat,
        lon: spot.lon,
        eventId: place.eventId ?? null,
      }))
    } catch (err) {
      setError(errorMessage(err))
      setBusy(false)
    }
  }

  return (
    <Dialog title="Linkup starten" onClose={onClose}>
      <View>
        <Label>{`Plek${place.eventId ? ' (evenement)' : ''}`}</Label>
        <Input value={placeName} onChangeText={setPlaceName} maxLength={200} autoCapitalize="sentences" />
      </View>
      {needsChat && (
        <View style={{ gap: 6 }}>
          <Label>Met wie</Label>
          {chats && chats.length === 0 && (
            <Txt variant="smallMuted">
              Je hebt nog geen chats.{' '}
              <Txt variant="small" style={{ color: p.brand }} onPress={() => { onClose(); router.navigate('/vrienden') }}>Start er een bij Vrienden</Txt>.
            </Txt>
          )}
          {(chats ?? []).map((c) => {
            const on = c.id === chatId
            return (
              <Pressable
                key={c.id}
                accessibilityRole="radio"
                accessibilityState={{ selected: on }}
                onPress={() => setChatId(c.id)}
                style={{
                  padding: 10,
                  borderRadius: Radius.sm,
                  borderWidth: 1.5,
                  borderColor: on ? p.brand : p.border,
                  backgroundColor: on ? p.brandSoft : p.surface2,
                }}>
                <Txt variant="strong">{chatTitle(c)}</Txt>
              </Pressable>
            )
          })}
        </View>
      )}
      <Txt variant="smallMuted">
        De linkup start nu. Iedereen in de chat krijgt de aanvraag en kiest zelf of en hoe hij komt; je ziet wanneer iedereen er is.
      </Txt>
      {error && <Banner style={{ marginBottom: 0 }}>{error}</Banner>}
      <View style={{ flexDirection: 'row', justifyContent: 'flex-end', gap: 8 }}>
        <Btn label="Annuleren" onPress={onClose} />
        <Btn variant="primary" label="Linkup starten" disabled={busy || !placeName.trim() || !chatId} onPress={() => void submit()} />
      </View>
    </Dialog>
  )
}

/** Knop om vanaf eender welke plek (evenement, bestemming) een linkup te starten; daarna open je de linkup in de chat. */
export function LinkupButton({ place, label = 'Linkup', variant = 'default' }: { place: LinkupPlace; label?: string; variant?: 'default' | 'primary' | 'ghost' }) {
  const [open, setOpen] = useState(false)
  const router = useRouter()
  return (
    <>
      <Btn label={label} variant={variant} onPress={() => setOpen(true)} />
      {open && (
        <LinkupDialog
          place={place}
          onClose={() => setOpen(false)}
          onCreated={(l) => {
            setOpen(false)
            router.navigate({ pathname: '/chat/[id]', params: { id: l.conversationId, openLinkup: l.id } })
          }}
        />
      )}
    </>
  )
}
