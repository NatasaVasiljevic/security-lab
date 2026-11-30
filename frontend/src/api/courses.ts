import type { Course, CreateCourseRequest } from '../types/course'
import { callJson, callNoContent } from './team21Http'
import type { ErrorCatalog, Send, Team21Result } from './team21Http'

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
  ]),
  fallback: { notFound: 'Kurs nije dostupan.' },
}

const coursePath = (id: string) => `/api/courses/${encodeURIComponent(id)}`

export function listCourses(send: Send, signal?: AbortSignal): Promise<Team21Result<Course[]>> {
  return callJson<Course[]>(send, '/api/courses', { signal }, catalog)
}

export function getCourse(send: Send, id: string, signal?: AbortSignal): Promise<Team21Result<Course>> {
  return callJson<Course>(send, coursePath(id), { signal }, catalog)
}

export function createCourse(send: Send, request: CreateCourseRequest, signal?: AbortSignal): Promise<Team21Result<Course>> {
  return callJson<Course>(send, '/api/courses', {
    method: 'POST',
    body: JSON.stringify(request),
    signal,
  }, catalog)
}

/** 204 No Content; archiving an already archived course also succeeds. */
export function archiveCourse(send: Send, id: string, signal?: AbortSignal): Promise<Team21Result<void>> {
  return callNoContent(send, `${coursePath(id)}/archive`, { method: 'POST', signal }, catalog)
}
