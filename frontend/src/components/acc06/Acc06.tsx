import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { useAuth } from '../../auth/AuthContext'
import { listCourses } from '../../api/courses'
import type { Send } from '../../api/team21Http'
import type { Course } from '../../types/course'
import GroupManagement from './GroupManagement'
import Team21ErrorBoundary from '../team21/Team21ErrorBoundary'
import StudentMaterials from './StudentMaterials'
import { useTeam21Action } from '../../hooks/useTeam21Action'

/**
 * ACC-06 for the signed-in user. Identity comes from the session; the server decides every right.
 * Keyed by user, so a logout or another sign-in starts from empty state.
 */
export default function Acc06() {
  const { user, isLoading, request } = useAuth()

  return (
    <section className="kt1" aria-labelledby="acc06-title">
      <div className="kt1-heading">
        <div>
          <p className="eyebrow">ACC-06</p>
          <h2 id="acc06-title">Grupe i vidljivost materijala</h2>
        </div>
      </div>

      {isLoading
        ? <p className="hint" role="status">Provera sesije…</p>
        : user
          ? (
            // Keyed by user too, so another user never inherits a failed workspace
            <Team21ErrorBoundary key={user.userId}>
              <Workspace key={user.userId} send={request} />
            </Team21ErrorBoundary>
          )
          : (
            <p className="notice">
              <Link to="/login">Prijavi se</Link> da bi video grupe i materijale svojih kurseva.
            </p>
          )}
    </section>
  )
}

function Workspace({ send }: { send: Send }) {
  const [courses, setCourses] = useState<Course[] | null>(null)
  const [courseId, setCourseId] = useState('')
  const [error, setError] = useState('')
  const { busy, run } = useTeam21Action()

  useEffect(() => {
    void run(signal => listCourses(send, signal)).then(outcome => {
      if (!outcome) return
      if (outcome.ok) {
        setCourses(outcome.data)
      } else {
        setCourses(null)
        setError(outcome.error.message)
      }
    })
  }, [run, send])

  const course = courses?.find(item => item.id === courseId)

  return (
    <>
      <fieldset className="session-row" disabled={busy}>
        <legend>Kurs</legend>

        {courses?.length === 0 && <p className="hint">Nemaš dostupnih kurseva.</p>}

        {courses && courses.length > 0 && (
          <label>
            Kurs
            <select value={courseId} onChange={event => setCourseId(event.target.value)}>
              <option value="">Izaberi kurs</option>
              {courses.map(item => (
                <option key={item.id} value={item.id}>
                  {item.code} · {item.name}{item.status === 'Archived' ? ' · arhiviran' : ''}
                </option>
              ))}
            </select>
          </label>
        )}
      </fieldset>

      <div className={`result${error ? ' error' : ''}`} role="status" aria-live="polite">
        {busy ? 'Učitavanje kurseva…' : error}
      </div>

      {course && (
        <div key={course.id}>
          <GroupManagement send={send} courseId={course.id} courseArchived={course.status === 'Archived'} />
          <StudentMaterials send={send} courseId={course.id} />
        </div>
      )}
    </>
  )
}
