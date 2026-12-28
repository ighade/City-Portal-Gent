import type { ReactNode } from 'react'

/** **vet** in een regel; verder blijft alles gewone tekst (nooit HTML). */
function inline(text: string, key: string): ReactNode[] {
  return text.split(/(\*\*[^*]+\*\*)/g).filter(Boolean).map((part, i) =>
    part.startsWith('**') && part.endsWith('**') && part.length > 4
      ? <strong key={`${key}-${i}`}>{part.slice(2, -2)}</strong>
      : part)
}

type Block = { kind: 'p'; lines: string[] } | { kind: 'ul' | 'ol'; items: string[] }

function blocks(content: string): Block[] {
  const out: Block[] = []
  for (const raw of content.split('\n')) {
    const line = raw.trimEnd()
    const bullet = /^\s*[-*•]\s+(.*)$/.exec(line)
    const numbered = /^\s*\d+[.)]\s+(.*)$/.exec(line)
    const last = out[out.length - 1]
    if (bullet || numbered) {
      const kind = bullet ? 'ul' : 'ol'
      const text = (bullet ?? numbered)![1]
      if (last?.kind === kind) last.items.push(text)
      else out.push({ kind, items: [text] })
    } else if (!line.trim()) {
      out.push({ kind: 'p', lines: [] })
    } else if (last?.kind === 'p') {
      last.lines.push(line)
    } else {
      out.push({ kind: 'p', lines: [line] })
    }
  }
  return out.filter((b) => b.kind !== 'p' || b.lines.length > 0)
}

/** Het antwoord van de assistent: alinea's, lijstjes en vet, zonder dat er HTML van het model doorheen komt. */
export function AssistantRichText({ content }: { content: string }) {
  return (
    <>
      {blocks(content).map((b, i) => {
        if (b.kind === 'p')
          return (
            <p key={i}>
              {b.lines.map((l, j) => <span key={j}>{j > 0 && <br />}{inline(l, `${i}-${j}`)}</span>)}
            </p>
          )
        const Tag = b.kind
        return <Tag key={i}>{b.items.map((t, j) => <li key={j}>{inline(t, `${i}-${j}`)}</li>)}</Tag>
      })}
    </>
  )
}
