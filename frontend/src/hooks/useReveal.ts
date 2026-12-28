import { useLayoutEffect } from 'react'
import type { RefObject } from 'react'
import { gsap } from 'gsap'

export const prefersReducedMotion = () =>
  typeof window !== 'undefined' && window.matchMedia('(prefers-reduced-motion: reduce)').matches

interface RevealOptions {
  /** Welke nakomelingen meedoen. */
  selector?: string
  y?: number
  duration?: number
  stagger?: number
  delay?: number
}

/**
 * Laat elementen met `data-reveal` bij hun eerste verschijning zacht inschuiven (GSAP).
 * Elk element animeert maar één keer: nieuwe kaarten bij oneindig scrollen of na een filter
 * komen er dus bij zonder dat de bestaande opnieuw knipperen. `deps` bepaalt wanneer er naar
 * nieuwe elementen gezocht wordt.
 */
export function useReveal(
  ref: RefObject<HTMLElement | null>,
  deps: readonly unknown[] = [],
  { selector = '[data-reveal]', y = 18, duration = 0.5, stagger = 0.06, delay = 0 }: RevealOptions = {},
) {
  useLayoutEffect(() => {
    const root = ref.current
    if (!root) return
    const targets = Array.from(root.querySelectorAll<HTMLElement>(selector)).filter((el) => !el.dataset.revealed)
    if (targets.length === 0) return
    for (const el of targets) el.dataset.revealed = '1'
    if (prefersReducedMotion()) return

    // Een CSS-transition op transform (bv. de hover van een kaart) zou de tween vertragen.
    for (const el of targets) el.style.transition = 'none'
    gsap.fromTo(
      targets,
      { autoAlpha: 0, y },
      {
        autoAlpha: 1,
        y: 0,
        duration,
        delay,
        // Meer dan een schermvol tegelijk laten binnenkomen leest als traagheid.
        stagger: { each: stagger, amount: Math.min(stagger * targets.length, 0.6) },
        ease: 'power3.out',
        overwrite: 'auto',
        clearProps: 'opacity,visibility,transform,transition',
      },
    )
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, deps)
}

/** Eenmalige in-animatie van de hele pagina bij een routewissel. */
export function fadeInPage(el: HTMLElement | null) {
  if (!el || prefersReducedMotion()) return
  gsap.fromTo(el, { autoAlpha: 0 }, { autoAlpha: 1, duration: 0.3, ease: 'power1.out', overwrite: 'auto', clearProps: 'opacity,visibility' })
}
