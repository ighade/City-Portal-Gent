// Meldt onverwachte fouten in de browser aan de backend, die ze doorstuurt naar Telegram.
const reported = new Set<string>()
// Ruis van de browser zelf of van extensies: niets aan te doen.
const noise = /^Script error\.?$|ResizeObserver loop/

function report(error: unknown, fallback: string) {
  const message = error instanceof Error ? `${error.name}: ${error.message}` : fallback
  if (noise.test(message) || reported.has(message) || reported.size >= 5) return
  reported.add(message)

  void fetch('/api/client-errors', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      message: message.slice(0, 500),
      stack: error instanceof Error ? error.stack?.slice(0, 2000) : undefined,
      page: window.location.pathname,
    }),
    keepalive: true,
  }).catch(() => {})
}

export function installErrorReporting() {
  window.addEventListener('error', (e) => report(e.error, e.message))
  window.addEventListener('unhandledrejection', (e) => {
    if (e.reason instanceof Error && e.reason.name === 'AbortError') return
    report(e.reason, `Unhandled rejection: ${String(e.reason)}`)
  })
}
