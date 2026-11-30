import './CoursesPage.css'
import { useCallback, useEffect, useMemo, useState } from 'react'
import { Link } from 'react-router-dom'
import { useAuth } from '../auth/AuthContext'
import { archiveCourse, createCourse, getCourse, listCourses } from '../api/courses'
import { toTeam21Error } from '../api/team21Http'
import type { Send, Team21ApiError } from '../api/team21Http'
import CourseForm from '../components/courses/CourseForm'
import CourseList from '../components/courses/CourseList'
import { useTeam21Action } from '../hooks/useTeam21Action'
import type { Course, CourseFilter, CreateCourseRequest } from '../types/course'

type Notice = { text: string; kind: 'success' | 'error' }
type Refresh = { courses: Course[]; error: null } | { courses: null; error: Team21ApiError }

/**
 * ACC-01 courses for the signed-in user, loaded from the server. The server decides which courses
 * are visible and who may create or archive; buttons here are convenience, not authorization.
 * Keyed by user, so a logout or another sign-in starts from empty state.
 */
export default function CoursesPage() {
  const { user, isLoading, request } = useAuth()

  return (
    <div className="courses-page">
      <header className="courses-header">
        <p className="eyebrow">SCUTUM / SECURITY LAB / ACC-01</p>
        <h1>Upravljanje kursevima</h1>
        <p className="courses-description">Kreiranje, pregled i arhiviranje kurseva.</p>
      </header>

      {isLoading
        ? <p className="count" role="status">Provera sesije…</p>
        : user
          ? <CoursesWorkspace key={user.userId} send={request} />
          : (
            <section className="courses-section">
              <p className="demo-note">
                <Link to="/login">Prijavi se</Link> da bi video svoje kurseve.
              </p>
            </section>
          )}
    </div>
  )
}

function CoursesWorkspace({ send }: { send: Send }) {
  const [courses, setCourses] = useState<Course[] | null>(null)
  const [details, setDetails] = useState<Course | null>(null)
  const [formOpen, setFormOpen] = useState(false)
  const [archiveId, setArchiveId] = useState<string | null>(null)
  const [notice, setNotice] = useState<Notice | null>(null)
  const [filter, setFilter] = useState<CourseFilter>('all')
  const [search, setSearch] = useState('')
  const { busy, run } = useTeam21Action()

  const list = courses ?? []
  const selected = list.find(course => course.id === archiveId && course.status === 'Active') ?? null

  const visible = useMemo(() => list.filter(course => {
    const matchesStatus = filter === 'all' || course.status === filter
    const text = `${course.code} ${course.name} ${course.description ?? ''}`.toLocaleLowerCase()
    return matchesStatus && text.includes(search.trim().toLocaleLowerCase())
  }), [list, filter, search])

  // 403 means the user may not see this data any more; 404 and a concurrent change mean the shown
  // list is out of date. Either way nothing stale stays on screen.
  const fail = useCallback((error: Team21ApiError) => {
    setNotice({ text: error.message, kind: 'error' })
    setDetails(null)
    setArchiveId(null)
    if (error.kind === 'forbidden' || error.kind === 'unauthorized') setCourses(null)
  }, [])

  // A successful reload keeps the current message, which may explain why the list was refreshed
  const reload = useCallback(async () => {
    const outcome = await run(signal => listCourses(send, signal))
    if (!outcome) return
    if (outcome.ok) setCourses(outcome.value)
    else fail(outcome.error)
  }, [run, send, fail])

  useEffect(() => { void reload() }, [reload])

  // After a denied or outdated change the list is read again: the server returns only what is allowed
  async function afterFailedChange(error: Team21ApiError) {
    fail(error)
    if (error.kind === 'forbidden' || error.kind === 'notFound' || error.reason === 'courseChanged') await reload()
  }

  // After a change the server's list is read again in the same request. A failed reread does not undo
  // the change, so it is reported apart from it: a "failed" create would invite a duplicate.
  async function refreshAfterChange(signal: AbortSignal): Promise<Refresh> {
    try {
      return { courses: await listCourses(send, signal), error: null }
    } catch (error) {
      if (signal.aborted) throw error
      return { courses: null, error: toTeam21Error(error) }
    }
  }

  function showChanged(done: string, refresh: Refresh) {
    if (refresh.courses) {
      setCourses(refresh.courses)
      setNotice({ text: done, kind: 'success' })
      return
    }

    // The change stays done; only the list could not be shown again
    const { error } = refresh
    if (error && (error.kind === 'forbidden' || error.kind === 'unauthorized')) setCourses(null)
    setNotice({ text: `${done} Lista nije osvežena: ${error?.message ?? ''} Klikni „Osveži listu".`, kind: 'error' })
  }

  async function create(input: CreateCourseRequest) {
    setNotice(null)
    const outcome = await run(async signal => {
      const created = await createCourse(send, input, signal)
      return { created, refresh: await refreshAfterChange(signal) }
    })
    if (!outcome) return
    if (!outcome.ok) return afterFailedChange(outcome.error)

    setFormOpen(false)
    showChanged(`Kurs "${outcome.value.created.name}" je kreiran.`, outcome.value.refresh)
  }

  async function confirmArchive() {
    if (!selected) return

    const target = selected
    setNotice(null)
    const outcome = await run(async signal => {
      await archiveCourse(send, target.id, signal)
      return refreshAfterChange(signal)
    })
    if (!outcome) return
    if (!outcome.ok) return afterFailedChange(outcome.error)

    setArchiveId(null)
    setDetails(current => current?.id === target.id ? null : current)
    showChanged(`Kurs "${target.name}" je arhiviran.`, outcome.value)
  }

  async function showDetails(courseId: string) {
    setNotice(null)
    const outcome = await run(signal => getCourse(send, courseId, signal))
    if (!outcome) return
    if (!outcome.ok) return afterFailedChange(outcome.error)

    setDetails(outcome.value)
  }

  return (
    <section className="courses-section">
      <div className="courses-section-header">
        <div>
          <h2>Kursevi</h2>
          <p>Kursevi koje server dozvoljava prijavljenom korisniku.</p>
        </div>

        <button
          type="button"
          className="secondary-button"
          disabled={busy}
          onClick={() => {
            setNotice(null)
            void reload()
          }}
        >
          Osveži listu
        </button>

        <button
          type="button"
          className="primary-button"
          disabled={formOpen || busy || courses === null}
          onClick={() => {
            setFormOpen(true)
            setNotice(null)
          }}
        >
          + Novi kurs
        </button>
      </div>

      {notice && (
        <p
          role={notice.kind === 'error' ? 'alert' : 'status'}
          className={notice.kind === 'error' ? 'form-error' : 'success-message'}
        >
          {notice.text}
        </p>
      )}

      {formOpen && (
        <CourseForm busy={busy} onCancel={() => setFormOpen(false)} onSave={create} />
      )}

      {courses === null && !notice && <p className="count" role="status">Učitavanje kurseva…</p>}

      {courses !== null && (
        <>
          <div className="toolbar">
            <label htmlFor="course-search">
              Pretraga
              <input
                id="course-search"
                type="search"
                value={search}
                onChange={event => setSearch(event.target.value)}
                placeholder="Šifra, naziv ili opis"
              />
            </label>

            <label htmlFor="course-filter">
              Status
              <select
                id="course-filter"
                value={filter}
                onChange={event => setFilter(event.target.value as CourseFilter)}
              >
                <option value="all">Svi</option>
                <option value="Active">Aktivni</option>
                <option value="Archived">Arhivirani</option>
              </select>
            </label>
          </div>

          <p className="count">Prikazano: {visible.length} / {list.length}</p>

          <CourseList
            courses={visible}
            busy={busy}
            onArchive={id => {
              setArchiveId(id)
              setNotice(null)
            }}
            onDetails={id => void showDetails(id)}
          />
        </>
      )}

      {details && (
        <section className="course-form" aria-labelledby="course-details-title">
          <h3 id="course-details-title">Detalji kursa</h3>
          <dl>
            <dt>Šifra</dt><dd>{details.code}</dd>
            <dt>Naziv</dt><dd>{details.name}</dd>
            <dt>Opis</dt><dd>{details.description || 'Opis nije unet.'}</dd>
            <dt>Status</dt><dd>{details.status === 'Archived' ? 'Arhiviran' : 'Aktivan'}</dd>
            <dt>Kreiran</dt><dd>{new Date(details.createdAt).toLocaleDateString('sr-RS')}</dd>
            {details.archivedAt && (
              <><dt>Arhiviran</dt><dd>{new Date(details.archivedAt).toLocaleDateString('sr-RS')}</dd></>
            )}
          </dl>
          <div className="form-actions">
            <button type="button" className="secondary-button" onClick={() => setDetails(null)}>
              Zatvori
            </button>
          </div>
        </section>
      )}

      {selected && (
        <div className="modal-overlay">
          <div className="archive-modal" role="dialog" aria-modal="true" aria-labelledby="archive-title">
            <h2 id="archive-title">Arhiviranje kursa</h2>
            <p>
              Da li želite da arhivirate kurs <strong>{selected.name}</strong>?
            </p>
            <p className="archive-warning">
              Kurs ostaje sačuvan u bazi. Novi upisi neće biti dozvoljeni.
            </p>
            <div className="form-actions">
              <button
                type="button"
                className="secondary-button"
                disabled={busy}
                onClick={() => setArchiveId(null)}
              >
                Otkaži
              </button>
              <button
                type="button"
                className="confirm-archive-button"
                disabled={busy}
                onClick={() => void confirmArchive()}
              >
                {busy ? 'Arhiviranje…' : 'Potvrdi arhiviranje'}
              </button>
            </div>
          </div>
        </div>
      )}
    </section>
  )
}
