import { useEffect, useState } from 'react'
import { getLabTitle, getUnlockStatus } from '../../api/prerequisites'
import type { UnlockStatus } from '../../api/prerequisites'

type MissingItem = { id: string; title: string }

type ViewState =
  | { kind: 'loading' }
  | { kind: 'error' }
  | { kind: 'ready'; missing: MissingItem[] }

const UNKNOWN_TITLE = 'Laboratorija (naziv nije dostupan)'

function isValidStatus(data: unknown): data is UnlockStatus {
  if (typeof data !== 'object' || data === null) {
    return false
  }
  const candidate = data as Partial<UnlockStatus>
  return (
    typeof candidate.isUnlocked === 'boolean' &&
    Array.isArray(candidate.missingPrerequisites) &&
    candidate.missingPrerequisites.every((id) => typeof id === 'string')
  )
}

async function loadState(laboratoryId: string): Promise<ViewState> {
  const status = await getUnlockStatus(laboratoryId)
  if (!status.ok || !isValidStatus(status.data)) {
    return { kind: 'error' }
  }
  const missing = await Promise.all(
    status.data.missingPrerequisites.map(async (id) => ({
      id,
      title: (await getLabTitle(id)) ?? UNKNOWN_TITLE,
    })),
  )
  return { kind: 'ready', missing }
}

type Props = { laboratoryId: string }

export default function StudentPrerequisites({ laboratoryId }: Props) {
  const [state, setState] = useState<ViewState>({ kind: 'loading' })

  useEffect(() => {
    let cancelled = false
    setState({ kind: 'loading' })
    loadState(laboratoryId).then((next) => {
      if (!cancelled) {
        setState(next)
      }
    })
    return () => {
      cancelled = true
    }
  }, [laboratoryId])

  return (
    <section aria-label="Preduslovi laboratorije">
      <h3>Šta treba prvo da završiš</h3>
      {state.kind === 'loading' && <p>Učitavanje...</p>}
      {state.kind === 'error' && <p role="status">Preduslovi trenutno nisu dostupni.</p>}
      {state.kind === 'ready' && state.missing.length === 0 && (
        <p>Nema preduslova koje treba prvo završiti.</p>
      )}
      {state.kind === 'ready' && state.missing.length > 0 && (
        <ul>
          {state.missing.map((item) => (
            <li key={item.id}>{item.title}</li>
          ))}
        </ul>
      )}
    </section>
  )
}