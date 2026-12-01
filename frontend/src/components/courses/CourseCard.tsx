
import type { Course } from '../../types/course'

interface Props {
  course: Course
  busy: boolean
  onArchive: (id: string) => void
  onDetails: (id: string) => void
}

export default function CourseCard({
  course,
  busy,
  onArchive,
  onDetails,
}: Props) {
  const isArchived = course.status === 'Archived'

  return (
    <article
      className={`course-card${isArchived ? ' is-archived' : ''}`}
    >
      <div className="course-card-top">
        <div>
          <h3>{course.name}</h3>

          <span className="course-code">
            {course.code}
          </span>
        </div>

        <span
          className={`course-status ${
            isArchived ? 'status-archived' : 'status-active'
          }`}
        >
          {isArchived ? 'Arhiviran' : 'Aktivan'}
        </span>
      </div>

      <p className="course-card-description">
        {course.description || 'Opis nije unet.'}
      </p>

      {isArchived && (
        <p className="course-archive-note">
          Istorija kursa je sačuvana.
          Novi upisi nisu dozvoljeni.
        </p>
      )}

      <div className="course-card-footer">
        <div className="course-card-dates">
          <span className="course-id">
            Kreiran:{' '}
            <time dateTime={course.createdAt}>
              {new Date(course.createdAt)
                .toLocaleDateString('sr-RS')}
            </time>
          </span>

          {isArchived && course.archivedAt && (
            <span className="course-id">
              Datum arhiviranja:{' '}
              <time dateTime={course.archivedAt}>
                {new Date(course.archivedAt)
                  .toLocaleDateString('sr-RS')}
              </time>
            </span>
          )}
        </div>

        <div className="course-card-actions">
          <button
            type="button"
            className="secondary-button"
            disabled={busy}
            aria-label={`Detalji kursa ${course.code}`}
            onClick={() => onDetails(course.id)}
          >
            Detalji
          </button>

          {!isArchived && (
            <button
              type="button"
              className="archive-button"
              disabled={busy}
              aria-label={`Arhiviraj kurs ${course.code}`}
              onClick={() => onArchive(course.id)}
            >
              Arhiviraj
            </button>
          )}
        </div>
      </div>
    </article>
  )
}
