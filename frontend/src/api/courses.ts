import type { Course, CreateCourseRequest } from '../types/course'
import { callJson, callNoContent } from './team21Http'
import type { ErrorCatalog, Send, Team21Result } from './team21Http'
import { arrayOf, isNullableString, isRecord, isString, oneOf } from './team21Validation'
import type { Validator } from './team21Validation'

/**
 * ACC-01 course API, the only client of /api/courses in the frontend (ACC-06 reuses listCourses).
 * The server filters which courses the signed-in user may see and decides who may create or archive.
 */
const catalog: ErrorCatalog = {
  details: new Map([
    ['Not allowed to create courses.', { message: 'Nemaš pravo da kreiraš kurs.', status: 403 }],
    ['Course code is required.', { message: 'Šifra kursa je obavezna.', status: 422 }],
    ['Course name is required.', { message: 'Naziv kursa je obavezan.', status: 422 }],
    ['Course code is too long.', { message: 'Šifra kursa je predugačka.', status: 422 }],
    ['Course name is too long.', { message: 'Naziv kursa je predugačak.', status: 422 }],
    ['Course description is too long.', { message: 'Opis kursa je predugačak.', status: 422 }],
    ['Course code already exists.', { message: 'Kurs sa tom šifrom već postoji.', status: 409 }],
    ['Course not found.', { message: 'Kurs nije dostupan.', status: 404 }],
    ['Course was modified concurrently. Please retry.', {
      message: 'Kurs je u međuvremenu izmenjen. Lista je osvežena, pokušaj ponovo.',
      reason: 'courseChanged',
      status: 409,
    }],
    // CourseService answers these with 503 before or at the commit
    ['Course change could not be recorded.', {
      message: 'Izmena kursa trenutno nije moguća. Osveži listu i pokušaj ponovo kasnije.',
      status: 503,
    }],
    ['Course change commit could not be confirmed.', {
      message: 'Izmena kursa nije potvrđena. Osveži listu i proveri stanje kursa pre nego što pokušaš ponovo.',
      reason: 'unconfirmed',
      status: 503,
    }],
  ]),
  fallback: { notFound: 'Kurs nije dostupan.' },
}

/**
 * CourseDto as the server sends it (camelCase; Guid and DateTime as strings; status is the enum name).
 * The server always sends a description string; null is accepted too, as the client type allows it.
 */
export const isCourse: Validator<Course> = (value): value is Course =>
  isRecord(value)
  && isString(value.id)
  && isString(value.code)
  && isString(value.name)
  && isNullableString(value.description)
  && oneOf('Active', 'Archived')(value.status)
  && isString(value.createdAt)
  && isNullableString(value.archivedAt)

const isCourseList = arrayOf(isCourse)

const coursePath = (id: string) => `/api/courses/${encodeURIComponent(id)}`

export function listCourses(send: Send, signal?: AbortSignal): Promise<Team21Result<Course[]>> {
  return callJson(send, '/api/courses', { signal }, catalog, isCourseList)
}

export function getCourse(send: Send, id: string, signal?: AbortSignal): Promise<Team21Result<Course>> {
  return callJson(send, coursePath(id), { signal }, catalog, isCourse)
}

export function createCourse(send: Send, request: CreateCourseRequest, signal?: AbortSignal): Promise<Team21Result<Course>> {
  return callJson(send, '/api/courses', {
    method: 'POST',
    body: JSON.stringify(request),
    signal,
  }, catalog, isCourse)
}

/** 204 No Content; archiving an already archived course also succeeds. */
export function archiveCourse(send: Send, id: string, signal?: AbortSignal): Promise<Team21Result<void>> {
  return callNoContent(send, `${coursePath(id)}/archive`, { method: 'POST', signal }, catalog)
}
