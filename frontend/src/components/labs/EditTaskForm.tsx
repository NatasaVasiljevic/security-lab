import { useEffect, useState } from 'react'
import { csrfFetch } from '../../auth/csrf'

interface TaskData {
  id: string
  title: string
  goal: string
  type: string
  version: number
  status: string
}

const LAB_TYPES = [
  'AccessControl',
  'LogAnalysis',
  'SecureConfiguration',
  'ThreatModel',
  'MfaAndSessions',
  'ContextualAuthorization',
  'IncidentResponse',
  'IsolatedEnvironment',
] as const

const DEFAULT_TYPE = 'AccessControl'

function emptyTask(taskId: string): TaskData {
  return {
    id: taskId,
    title: '',
    goal: '',
    type: DEFAULT_TYPE,
    version: 0,
    status: '',
  }
}

export interface EditTaskFormProps {
  /** Identifier selected by the calling task list; never editable by the user. */
  taskId: string
  onClose?: () => void
}

function isValidLabType(value: unknown): value is typeof LAB_TYPES[number] {
  return typeof value === 'string' && LAB_TYPES.includes(value as typeof LAB_TYPES[number])
}

function validateServerTask(taskId: string, data: unknown): TaskData {
  if (!data || typeof data !== 'object') {
    throw new Error('Server je vratio neispravne podatke o zadatku.')
  }

  const raw = data as Record<string, unknown>

  if (typeof raw.id !== 'string' || raw.id !== taskId) {
    throw new Error('Server je vratio neispravne podatke o zadatku.')
  }
  if (typeof raw.title !== 'string' || raw.title.trim() === '' || raw.title.length > 120 || Array.from(raw.title).some(char => /[\u0000-\u001F\u007F]/.test(char))) {
    throw new Error('Server je vratio neispravne podatke o zadatku.')
  }
  if (typeof raw.goal !== 'string' || raw.goal.length > 2000 || Array.from(raw.goal).some(char => /[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F]/.test(char))) {
    throw new Error('Server je vratio neispravne podatke o zadatku.')
  }
  if (!isValidLabType(raw.type)) {
    throw new Error('Server je vratio neispravne podatke o zadatku.')
  }
  if (typeof raw.version !== 'number' || !Number.isInteger(raw.version) || raw.version < 1) {
    throw new Error('Server je vratio neispravne podatke o zadatku.')
  }
  if (raw.status !== 'Draft') {
    throw new Error('Zadatak nije u statusu nacrta i ne može da se uređuje.')
  }

  return {
    id: raw.id,
    title: raw.title,
    goal: raw.goal,
    type: raw.type,
    version: raw.version,
    status: raw.status,
  }
}

export function EditTaskForm({ taskId, onClose }: EditTaskFormProps) {
  const [task, setTask] = useState<TaskData>(() => emptyTask(taskId))
  const [loading, setLoading] = useState(true)
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState('')
  const [success, setSuccess] = useState('')
  const [loaded, setLoaded] = useState(false)

  useEffect(() => {
    const controller = new AbortController()
    setTask(emptyTask(taskId))
    setLoading(true)
    setError('')
    setSuccess('')
    setLoaded(false)

    if (!taskId.trim()) {
      setError('Nije odabran zadatak.')
      setLoading(false)
      return () => controller.abort()
    }

    void fetch(`/api/authoring/drafts/${encodeURIComponent(taskId)}`, {
      signal: controller.signal,
      credentials: 'same-origin',
    }).then(async response => {
      if (!response.ok) throw new Error(`Učitavanje zadatka nije uspelo (HTTP ${response.status}).`)
      const data: unknown = await response.json()
      const normalized = validateServerTask(taskId, data)
      if (!controller.signal.aborted) {
        setTask(normalized)
        setLoaded(true)
      }
    }).catch((cause: unknown) => {
      if (!controller.signal.aborted) {
        setError(cause instanceof Error ? cause.message : 'Učitavanje zadatka nije uspelo.')
        setTask(emptyTask(taskId))
        setLoaded(false)
      }
    }).finally(() => {
      if (!controller.signal.aborted) setLoading(false)
    })

    return () => controller.abort()
  }, [taskId])

  async function handleSubmit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!task || saving) return

    setError('')
    setSuccess('')

    if (!loaded) {
      setError('Zadatak nije uspešno učitan. Sačuvanje je blokirano dok se validan odgovor ne vrati.')
      return
    }

    const title = task.title.trim()
    const goal = task.goal.trim()
    if (!title) {
      setError('Naslov zadatka je obavezan.')
      return
    }
    if (title.length > 120) {
      setError('Naslov zadatka može imati najviše 120 znakova.')
      return
    }
    if (goal.length > 2000) {
      setError('Opis zadatka može imati najviše 2000 znakova.')
      return
    }

    if (task.type && !LAB_TYPES.includes(task.type as typeof LAB_TYPES[number])) {
      setError('Nepoznat tip zadatka. Odaberite jedan od ponuđenih tipova.')
      return
    }

    setSaving(true)
    try {
      const body = {
        title,
        goal,
        type: task.type ?? DEFAULT_TYPE,
        expectedVersion: task.version,
      }

      const response = await csrfFetch(`/api/authoring/drafts/${encodeURIComponent(taskId)}`, {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        credentials: 'same-origin',
        body: JSON.stringify(body),
      })
      if (!response.ok) {
        if (response.status === 409) {
          try {
            const body = await response.json() as { error?: unknown }
            if (body.error === 'draft_not_editable')
              throw new Error('Nacrt više nije moguće uređivati.')
            if (body.error === 'conflict')
              throw new Error('Verzija nacrta je zastarela. Ponovo učitajte podatke pre čuvanja.')
          } catch (cause) {
            if (cause instanceof Error && (cause.message.includes('nije moguće uređivati') || cause.message.includes('zastarela'))) throw cause
          }
        }
        throw new Error(`Čuvanje nije uspelo (HTTP ${response.status}). Izmene nisu potvrđene.`)
      }

      const updated = validateServerTask(taskId, await response.json())
      setTask(updated)
      setLoaded(true)
      setSuccess('Izmene su uspešno sačuvane.')
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : 'Čuvanje nije uspelo. Izmene nisu potvrđene.')
    } finally {
      setSaving(false)
    }
  }

  if (loading) return <p role="status">Učitavanje zadatka...</p>

  return (
    <section className="labs-form" aria-labelledby="edit-task-heading">
      <div className="labs-panel-head">
        <h3 id="edit-task-heading">Uređivanje zadatka (AUT-01)</h3>
        {onClose && <button type="button" className="labs-search-secondary" onClick={onClose}>Zatvori</button>}
      </div>
      <p>ID zadatka: <span>{task.id}</span></p>
      {error && <p role="alert">{error}</p>}
      {success && <p role="status">{success}</p>}

      <form onSubmit={handleSubmit} noValidate>
        <div className="labs-field">
          <label htmlFor="edit-task-title">Naslov zadatka</label>
          <input
            id="edit-task-title"
            value={task.title}
            onChange={event => setTask({ ...task, title: event.target.value })}
            required
            maxLength={120}
          />
        </div>

        <div className="labs-field">
          <label htmlFor="edit-task-goal">Opis zadatka</label>
          <textarea
            id="edit-task-goal"
            value={task.goal}
            onChange={event => setTask(current => current ? { ...current, goal: event.target.value } : current)}
            rows={5}
            maxLength={2000}
          />
        </div>

        <div className="labs-field">
          <label htmlFor="edit-task-type">Tip zadatka</label>
          <select
            id="edit-task-type"
            value={task.type ?? DEFAULT_TYPE}
            onChange={event => setTask({ ...task, type: event.target.value })}
          >
            {LAB_TYPES.map(type => (
              <option key={type} value={type}>{type}</option>
            ))}
          </select>
        </div>

        <button type="submit" disabled={saving}>{saving ? 'Čuvanje...' : 'Sačuvaj izmene'}</button>
      </form>
    </section>
  )
}
