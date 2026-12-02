
import './CoursesPage.css'
import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Link } from 'react-router-dom'
import { useAuth } from '../auth/AuthContext'
import { archiveCourse, createCourse, getCourse, listCourses } from '../api/courses'
import { ok } from '../api/team21Http'
import type { Send, Team21ApiError } from '../api/team21Http'
import CourseForm from '../components/courses/CourseForm'
import CourseList from '../components/courses/CourseList'
import ArchiveCourseDialog from '../components/courses/ArchiveCourseDialog'
import Team21ErrorBoundary from '../components/team21/Team21ErrorBoundary'
import { useTeam21Action } from '../hooks/useTeam21Action'
import type { Course, CourseFilter, CreateCourseRequest } from '../types/course'

type Notice = { text: string; kind: 'success' | 'error' }

// The user may no longer see this data
const isAccessLoss = (error: Team21ApiError) =>
  error.kind === 'forbidden' || error.kind === 'unauthorized'

type Refresh =
  | { courses: Course[]; error: null }
  | { courses: null; error: Team21ApiError }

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
        <p className="courses-description">
          Kreiranje, pregled i arhiviranje kurseva.
        </p>
      </header>

      {isLoading
        ? <p className="count" role="status">Provera sesije…</p>
        : user
          ? (
            // Keyed by user too, so another user never inherits a failed workspace
            <Team21ErrorBoundary key={user.userId}>
              <CoursesWorkspace key={user.userId} send={request} />
            </Team21ErrorBoundary>
          )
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
  // The list on screen is an earlier one: the last read failed without taking away access
  const [listStale, setListStale] = useState(false)
  const { busy, run } = useTeam21Action()

  const list = courses ?? []

  const selected =
    list.find(course =>
      course.id === archiveId && course.status === 'Active'
    ) ?? null

  const archiveTriggerRef = useRef<HTMLButtonElement | null>(null)
  const workspaceRef = useRef<HTMLElement>(null)
  const headingRef = useRef<HTMLHeadingElement>(null)
  const wasArchiveOpenRef = useRef(false)

  const archiveOpen = selected !== null

  // Restore focus when the archive dialog closes.
  // If the original button is no longer available, focus the section heading.
  useEffect(() => {
    if (!archiveOpen && wasArchiveOpenRef.current) {
      const trigger = archiveTriggerRef.current

      if (trigger?.isConnected && !trigger.disabled) {
        trigger.focus()
      } else {
        headingRef.current?.focus()
      }

      archiveTriggerRef.current = null
    }

    wasArchiveOpenRef.current = archiveOpen
  }, [archiveOpen])

  const visible = useMemo(() => list.filter(course => {
    const matchesStatus =
      filter === 'all' || course.status === filter

    const text =
      `${course.code} ${course.name} ${course.description ?? ''}`
        .toLocaleLowerCase()

    return matchesStatus &&
      text.includes(search.trim().toLocaleLowerCase())
  }), [list, filter, search])

  // Nothing protected stays on screen: list, details and a pending archive go together
  const dropProtected = useCallback(() => {
    setCourses(null)
    setDetails(null)
    setArchiveId(null)
  }, [])

  // The server's list is the truth. Details and a pending archive follow it: a course that is no longer
  // in the list is dropped, one that is still there shows the server's current version.
  const applyCourses = useCallback((next: Course[]) => {
    setCourses(next)
    setListStale(false)

    setDetails(current =>
      current
        ? next.find(course => course.id === current.id) ?? null
        : null
    )

    setArchiveId(current =>
      current !== null && next.some(course => course.id === current)
        ? current
        : null
    )
  }, [])

  // 403 means the user may not see this data any more; 404 and a concurrent change mean the shown
  // list is out of date. Either way nothing stale stays on screen.
  const fail = useCallback((error: Team21ApiError) => {
    setNotice({
      text: error.message,
      kind: 'error',
    })

    if (isAccessLoss(error)) {
      dropProtected()
    } else {
      setDetails(null)
      setArchiveId(null)
    }
  }, [dropProtected])

  // A successful reload keeps the current message, which may explain why the list was refreshed.
  // Returns the error of a failed reload, or null.
  const reload = useCallback(async (): Promise<Team21ApiError | null> => {
    const outcome = await run(signal => listCourses(send, signal))

    if (!outcome) return null

    if (outcome.ok) {
      applyCourses(outcome.data)
      return null
    }

    fail(outcome.error)
    setListStale(true)

    return outcome.error
  }, [run, send, applyCourses, fail])

  useEffect(() => {
    void reload()
  }, [reload])

  // After a denied, outdated or unconfirmed change the list is read again: the server returns only what
  // is allowed, and an unconfirmed change shows up in it if it happened. The change itself is never sent
  // again automatically. If that reread fails too, the old list may still show the resource the server
  // just refused, so it is dropped instead of being shown as current.
  async function afterFailedChange(error: Team21ApiError) {
    fail(error)

    if (
      error.kind !== 'forbidden' &&
      error.kind !== 'notFound' &&
      error.reason !== 'courseChanged' &&
      error.reason !== 'unconfirmed'
    ) return

    const rereadError = await reload()

    if (rereadError) {
      dropProtected()

      setNotice({
        text: `${error.message} Lista nije osvežena: ${rereadError.message} Klikni „Osveži listu".`,
        kind: 'error',
      })
    }
  }

  // After a change the server's list is read again in the same request. A failed reread does not undo
  // the change, so it is reported apart from it: a "failed" create would invite a duplicate.
  async function refreshAfterChange(
    signal: AbortSignal
  ): Promise<Refresh> {
    const list = await listCourses(send, signal)

    return list.ok
      ? { courses: list.data, error: null }
      : { courses: null, error: list.error }
  }

  // `done` names the course; `doneWithoutName` still confirms the change (so it is not sent again)
  // when the user may no longer see the course, without showing its data.
  function showChanged(
    done: string,
    doneWithoutName: string,
    refresh: Refresh
  ) {
    if (refresh.courses) {
      applyCourses(refresh.courses)

      setNotice({
        text: done,
        kind: 'success',
      })

      return
    }

    // The change stays done; only the list could not be shown again
    const { error } = refresh
    const accessLost = isAccessLoss(error)

    if (accessLost) dropProtected()

    setNotice({
      text: `${accessLost ? doneWithoutName : done} Lista nije osvežena: ${error.message} Klikni „Osveži listu".`,
      kind: 'error',
    })
  }

  async function create(input: CreateCourseRequest) {
    setNotice(null)

    const outcome = await run(async signal => {
      const created = await createCourse(send, input, signal)

      if (!created.ok) return created

      return ok({
        created: created.data,
        refresh: await refreshAfterChange(signal),
      })
    })

    if (!outcome) return

    if (!outcome.ok) {
      // The course may exist now: the form closes, so the same create cannot be sent again before
      // the list has been read (and "+ Novi kurs" stays off while there is no list)
      if (outcome.error.reason === 'unconfirmed') setFormOpen(false)
      return afterFailedChange(outcome.error)
    }

    setFormOpen(false)

    showChanged(
      `Kurs "${outcome.data.created.name}" je kreiran.`,
      'Kurs je kreiran.',
      outcome.data.refresh
    )
  }

  async function confirmArchive() {
    if (!selected) return

    const target = selected

    setNotice(null)

    const outcome = await run(async signal => {
      const archived = await archiveCourse(send, target.id, signal)

      if (!archived.ok) return archived

      return ok(await refreshAfterChange(signal))
    })

    if (!outcome) return

    if (!outcome.ok) {
      return afterFailedChange(outcome.error)
    }

    setArchiveId(null)

    setDetails(current =>
      current?.id === target.id ? null : current
    )

    showChanged(
      `Kurs "${target.name}" je arhiviran.`,
      'Kurs je arhiviran.',
      outcome.data
    )
  }

  async function showDetails(courseId: string) {
    setNotice(null)

    const outcome = await run(signal =>
      getCourse(send, courseId, signal)
    )

    if (!outcome) return

    if (!outcome.ok) {
      return afterFailedChange(outcome.error)
    }

    setDetails(outcome.data)
  }

  return (
    <section className="courses-section" ref={workspaceRef}>
      <div className="courses-section-header">
        <div>
          <h2 ref={headingRef} tabIndex={-1}>
            Kursevi
          </h2>

          <p>
            Kursevi koje server dozvoljava prijavljenom korisniku.
          </p>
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
          className={
            notice.kind === 'error'
              ? 'form-error'
              : 'success-message'
          }
        >
          {notice.text}
        </p>
      )}

      {formOpen && (
        <CourseForm
          busy={busy}
          onCancel={() => setFormOpen(false)}
          onSave={create}
        />
      )}

      {courses === null && !notice && (
        <p className="count" role="status">
          Učitavanje kurseva…
        </p>
      )}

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
                onChange={event =>
                  setFilter(event.target.value as CourseFilter)
                }
              >
                <option value="all">Svi</option>
                <option value="Active">Aktivni</option>
                <option value="Archived">Arhivirani</option>
              </select>
            </label>
          </div>

          <p className="count">
            Prikazano: {visible.length} / {list.length}
          </p>

          {listStale && (
            <p className="count">
              Prikazana lista je od ranije i nije potvrđena. Klikni „Osveži listu".
            </p>
          )}

          <CourseList
            courses={visible}
            busy={busy}
            onArchive={id => {
              const course = list.find(item => item.id === id)

              archiveTriggerRef.current = Array.from(
                workspaceRef.current
                  ?.querySelectorAll<HTMLButtonElement>('button') ?? [],
              ).find(button =>
                button.getAttribute('aria-label') ===
                `Arhiviraj kurs ${course?.code}`,
              ) ?? null

              setArchiveId(id)
              setNotice(null)
            }}
            onDetails={id => void showDetails(id)}
          />
        </>
      )}

      {details && (
        <section
          className="course-form"
          aria-labelledby="course-details-title"
        >
          <h3 id="course-details-title">Detalji kursa</h3>

          <dl>
            <dt>Šifra</dt>
            <dd>{details.code}</dd>

            <dt>Naziv</dt>
            <dd>{details.name}</dd>

            <dt>Opis</dt>
            <dd>{details.description || 'Opis nije unet.'}</dd>

            <dt>Status</dt>
            <dd>
              {details.status === 'Archived'
                ? 'Arhiviran'
                : 'Aktivan'}
            </dd>

            <dt>Kreiran</dt>
            <dd>
              {new Date(details.createdAt).toLocaleDateString('sr-RS')}
            </dd>

            {details.archivedAt && (
              <>
                <dt>Arhiviran</dt>
                <dd>
                  {new Date(details.archivedAt).toLocaleDateString('sr-RS')}
                </dd>
              </>
            )}
          </dl>

          <div className="form-actions">
            <button
              type="button"
              className="secondary-button"
              onClick={() => setDetails(null)}
            >
              Zatvori
            </button>
          </div>
        </section>
      )}

      {selected && (
        <ArchiveCourseDialog
          courseName={selected.name}
          busy={busy}
          onCancel={() => setArchiveId(null)}
          onConfirm={() => void confirmArchive()}
        />
      )}
    </section>
  )
}
