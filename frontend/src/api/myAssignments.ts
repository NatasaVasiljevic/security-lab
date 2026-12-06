import { apiRequest, type ApiError, type ApiResult } from './http'

// ASN-02 (team 16): the logged-in student's assignments.
// The server picks the student from the session cookie and filters by active enrollment.
// The client never sends a student ID and makes no access decisions.

export const MY_ASSIGNMENTS_PATH = '/api/me/assignments'

export type MyAssignment = {
  assignmentId: string
  courseId: string
  publishedLabRevisionId: string
  availableFromUtc: string | null
  dueAtUtc: string
  maxAttempts: number
  // ASN-07: computed by the server. Missing prerequisites are limited to assignments the student already sees.
  isLocked: boolean
  missingAssignmentIds: string[]
  // ASN-10: basic reason computed by the server. Values the client does not know are shown as unavailable.
  availability: string
  // Display only; null when the course name is not available.
  courseName: string | null
  // ASN-07: display only; null when the lab title is not available.
  labTitle: string | null
}

type MyAssignmentsResponse = {
  assignments: MyAssignment[]
  correlationId: string
}

function isMyAssignment(value: unknown): value is MyAssignment {
  if (!value || typeof value !== 'object') return false
  const a = value as Record<string, unknown>
  return typeof a.assignmentId === 'string'
    && typeof a.courseId === 'string'
    && typeof a.publishedLabRevisionId === 'string'
    && (a.availableFromUtc === null || typeof a.availableFromUtc === 'string')
    && typeof a.dueAtUtc === 'string'
    && typeof a.maxAttempts === 'number'
    && typeof a.isLocked === 'boolean'
    && Array.isArray(a.missingAssignmentIds)
    && a.missingAssignmentIds.every(id => typeof id === 'string')
    && typeof a.availability === 'string'
    && (a.courseName === null || typeof a.courseName === 'string')
    && (a.labTitle === undefined || a.labTitle === null || typeof a.labTitle === 'string')
}

// Only the documented fields are kept, so anything extra the server might add is never rendered.
function toMyAssignment(a: MyAssignment): MyAssignment {
  return {
    assignmentId: a.assignmentId,
    courseId: a.courseId,
    publishedLabRevisionId: a.publishedLabRevisionId,
    availableFromUtc: a.availableFromUtc,
    dueAtUtc: a.dueAtUtc,
    maxAttempts: a.maxAttempts,
    isLocked: a.isLocked,
    missingAssignmentIds: [...a.missingAssignmentIds],
    availability: a.availability,
    courseName: a.courseName,
    labTitle: a.labTitle ?? null,
  }
}

export async function getMyAssignments(): Promise<ApiResult<MyAssignment[]>> {
  const result = await apiRequest<MyAssignmentsResponse>('GET', MY_ASSIGNMENTS_PATH)
  if (!result.ok) return result

  const list = result.data?.assignments
  if (!Array.isArray(list) || !list.every(isMyAssignment)) {
    return { ok: false, error: { status: 200, code: 'invalid_response', message: 'Server je vratio neočekivan odgovor.' } }
  }
  return { ok: true, data: list.map(toMyAssignment) }
}

/**
 * Formats a UTC timestamp in the viewer's local time and names the time zone. Display only.
 * ASN-15 asks for the course time zone; the API does not return it yet.
 */
export function formatUtcForDisplay(iso: string): string {
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return iso
  // dateStyle/timeStyle cannot be combined with timeZoneName, so the parts are listed explicitly.
  return d.toLocaleString('sr-Latn-RS', {
    day: 'numeric', month: 'short', year: 'numeric',
    hour: '2-digit', minute: '2-digit',
    timeZoneName: 'short',
  })
}

// ASN-04 (team 15) + ASN-07 (team 16): the student starts an attempt. Every check is on the server
// (session, access, availability, attempt limit, prerequisites); the client only sends the request.
export type StartedAttempt = { attemptId: string; assignmentId: string }

export function startAttemptPath(assignmentId: string): string {
  return `/api/assignments/${encodeURIComponent(assignmentId)}/attempts`
}

/**
 * No body and no student ID: the server takes the student from the session.
 * A new Idempotency-Key per start request; the server returns the same attempt for the same key.
 */
export async function startAttempt(assignmentId: string): Promise<ApiResult<StartedAttempt>> {
  const result = await apiRequest<StartedAttempt>('POST', startAttemptPath(assignmentId), undefined, {
    'Idempotency-Key': crypto.randomUUID(),
  })
  if (!result.ok) return result

  const d = result.data as unknown as Record<string, unknown> | undefined
  if (!d || typeof d.attemptId !== 'string' || d.assignmentId !== assignmentId) {
    return { ok: false, error: { status: 201, code: 'invalid_response', message: 'Server je vratio neočekivan odgovor.' } }
  }
  return { ok: true, data: { attemptId: d.attemptId, assignmentId: d.assignmentId } }
}

const START_ATTEMPT_ERRORS: Record<string, string> = {
  prerequisite_not_met: 'Prvo uradite prethodne zadatke.',
  attempt_limit_reached: 'Iskoristili ste sve pokušaje za ovaj zadatak.',
  assignment_unavailable: 'Zadatak trenutno nije dostupan.',
  access_denied: 'Nemate dozvolu da započnete ovaj zadatak.',
  assignments_unavailable: 'Servis trenutno nije dostupan. Pokušajte kasnije.',
}

/** Text for a refused start. Unknown codes get a generic text and are never treated as success. */
export function startAttemptErrorMessage(error: ApiError): string {
  if (error.status === 401) return 'Sesija je istekla ili niste prijavljeni.'
  if (error.status === 0) return error.message
  if (Object.hasOwn(START_ATTEMPT_ERRORS, error.code)) return START_ATTEMPT_ERRORS[error.code]
  if (error.status === 403) return START_ATTEMPT_ERRORS.access_denied
  return 'Pokušaj nije pokrenut. Pokušajte ponovo.'
}
