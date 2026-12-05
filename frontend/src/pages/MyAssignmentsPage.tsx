import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import type { ApiError, ApiResult } from '../api/http'
import {
  formatUtcForDisplay, getMyAssignments, startAttempt, startAttemptErrorMessage,
  type MyAssignment, type StartedAttempt,
} from '../api/myAssignments'

type Props = {
  load?: () => Promise<ApiResult<MyAssignment[]>>
  start?: (assignmentId: string) => Promise<ApiResult<StartedAttempt>>
}

type Notice = { ok: boolean; text: string }

// ASN-10: the server decides availability and its basic reason; the page only translates it.
// Anything else, including a value added later, is shown as unavailable and never as available.
const AVAILABILITY_TEXT: Record<string, string> = {
  available: 'Dostupno',
  notYetAvailable: 'Još nije dostupno',
  deadlinePassed: 'Rok je istekao',
  locked: 'Zaključano',
  archived: 'Arhivirano',
}

// ASN-07: the lab title when the server has it, otherwise the lab revision.
function labLabel(assignment: MyAssignment) {
  return assignment.labTitle ?? assignment.publishedLabRevisionId
}

// ASN-07: a missing prerequisite is named only when it is an assignment already in this list,
// so the page never reveals anything the student cannot see.
function AvailabilityStatus({ assignment, byId }: { assignment: MyAssignment; byId: Map<string, MyAssignment> }) {
  const text = Object.hasOwn(AVAILABILITY_TEXT, assignment.availability)
    ? AVAILABILITY_TEXT[assignment.availability]
    : 'Nije dostupno'
  if (assignment.availability !== 'locked') return <>{text}</>
  const missing = assignment.missingAssignmentIds
    .map(id => byId.get(id))
    .filter((a): a is MyAssignment => a !== undefined)
  return <>
    {text}
    {missing.length > 0 && <>
      <br />
      <span className="muted">Prvo uradite: {missing.map(labLabel).join(', ')}</span>
    </>}
  </>
}

// ASN-02 (team 16): "Moji zadaci". Shows exactly what the server returned for the session's student.
// No filtering or deadline decisions here: the browser is outside the trust boundary (OPS-09, SEC-01).
export default function MyAssignmentsPage({ load = getMyAssignments, start = startAttempt }: Props) {
  const [items, setItems] = useState<MyAssignment[] | null>(null)
  const [error, setError] = useState<ApiError | null>(null)
  const [loading, setLoading] = useState(true)
  const [starting, setStarting] = useState<string | null>(null)
  const [notice, setNotice] = useState<Notice | null>(null)
  // Blocks a second start before React re-renders the disabled button (double click).
  const startInFlight = useRef(false)

  const refresh = useCallback(async () => {
    setLoading(true)
    setError(null)
    const r = await load()
    setLoading(false)
    if (r.ok) setItems(r.data)
    else {
      setItems(null)
      setError(r.error)
    }
  }, [load])

  useEffect(() => { void refresh() }, [refresh])

  // ASN-04: the button is only a shortcut. The server decides again whether the start is allowed.
  async function handleStart(assignmentId: string) {
    if (startInFlight.current) return
    startInFlight.current = true
    setStarting(assignmentId)
    setNotice(null)
    const r = await start(assignmentId)
    setNotice(r.ok
      ? { ok: true, text: 'Pokušaj je pokrenut.' }
      : { ok: false, text: startAttemptErrorMessage(r.error) })
    setStarting(null)
    startInFlight.current = false
    // Status and attempts may have changed on the server.
    await refresh()
  }

  const byId = useMemo(() => new Map((items ?? []).map(a => [a.assignmentId, a])), [items])

  return (
    <section className="card" aria-labelledby="my-assignments-title">
      <div className="card-head">
        <h2 id="my-assignments-title">Moji zadaci</h2>
        <button className="secondary" onClick={() => void refresh()} disabled={loading}>Osveži</button>
      </div>
      <p className="muted">Laboratorije dodeljene na kursevima na koje ste upisani. Vremena su prikazana u vašoj vremenskoj zoni.</p>

      {loading && items == null && <p className="muted" role="status">Učitavanje…</p>}

      {error && (
        <div className="alert alert-error" role="alert">
          <p>{error.status === 401 ? 'Sesija je istekla ili niste prijavljeni.' : error.message}</p>
          {error.status === 401 && <Link to="/login">Prijavite se ponovo</Link>}
        </div>
      )}

      {notice && (
        <div className={`alert ${notice.ok ? 'alert-ok' : 'alert-error'}`} role={notice.ok ? 'status' : 'alert'}>
          <p>{notice.text}</p>
        </div>
      )}

      {items != null && items.length === 0 && <p className="muted">Trenutno nemate dodeljenih zadataka.</p>}

      {items != null && items.length > 0 && (
        <table className="table">
          <thead>
            <tr>
              <th scope="col">Kurs</th>
              <th scope="col">Laboratorija</th>
              <th scope="col">Dostupno od</th>
              <th scope="col">Rok</th>
              <th scope="col">Najviše pokušaja</th>
              <th scope="col">Status</th>
              <th scope="col">Akcija</th>
            </tr>
          </thead>
          <tbody>
            {items.map(a => (
              <tr key={a.assignmentId}>
                <td>{a.courseName ?? <span className="muted">Naziv kursa nije dostupan</span>}</td>
                <td>
                  {labLabel(a)}
                  {a.labTitle != null && <><br /><span className="muted">{a.publishedLabRevisionId}</span></>}
                </td>
                <td>{a.availableFromUtc ? formatUtcForDisplay(a.availableFromUtc) : 'Odmah'}</td>
                <td>{formatUtcForDisplay(a.dueAtUtc)}</td>
                <td>{a.maxAttempts}</td>
                <td><AvailabilityStatus assignment={a} byId={byId} /></td>
                <td>
                  {a.availability === 'available' && (
                    <button
                      type="button"
                      onClick={() => void handleStart(a.assignmentId)}
                      disabled={starting !== null}
                      aria-label={`Započni pokušaj: ${a.publishedLabRevisionId}`}
                    >
                      {starting === a.assignmentId ? 'Pokretanje…' : 'Započni pokušaj'}
                    </button>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  )
}
