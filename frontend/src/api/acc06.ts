import { NetworkError } from '../models/ApiErrors'
import type { Course } from '../types/course'

/**
 * ACC-06 API client. Every call goes through the caller's `send`, which in the app is
 * AuthContext.request: the session cookie authenticates, the CSRF header is added to POST and DELETE,
 * and a 401 signs the user out. The client never says who the actor is; the server decides that and
 * every permission. Checks in the UI are convenience only.
 */
export type Send = (input: RequestInfo | URL, init?: RequestInit) => Promise<Response>

export type Group = {
  id: string
  courseId: string
  name: string
  status: 'Active' | 'Archived'
}

export type GroupMember = {
  id: string
  groupId: string
  userId: string
  joinedAt: string
}

/** A material reference (type and id). The content itself is served by its owner module. */
export type Material = {
  type: string
  materialId: string
}

export type Acc06ErrorKind =
  | 'badRequest'
  | 'validation'
  | 'unauthorized'
  | 'forbidden'
  | 'notFound'
  | 'conflict'
  | 'network'
  | 'unknown'

/** Known server reasons the UI reacts to; anything else is reported only by its kind. */
export type Acc06Reason =
  | 'courseArchived'
  | 'groupArchived'
  | 'memberNotFound'
  | null

export class Acc06Error extends Error {
  constructor(
    public readonly kind: Acc06ErrorKind,
    message: string,
    public readonly reason: Acc06Reason = null,
    public readonly status?: number,
  ) {
    super(message)
    this.name = 'Acc06Error'
  }
}

// Server texts are matched exactly and shown in Serbian; an unknown text is never rendered as is.
const knownDetails: Record<string, { message: string; reason?: Acc06Reason }> = {
  'A group with this name already exists in the course.': { message: 'Grupa sa tim nazivom već postoji u kursu.' },
  'Course is archived.': { message: 'Kurs je arhiviran, izmene nisu dozvoljene.', reason: 'courseArchived' },
  'Group is archived.': { message: 'Grupa je arhivirana, izmene nisu dozvoljene.', reason: 'groupArchived' },
  'Student is already a member of this group.': { message: 'Student je već član ove grupe.' },
  'Group member not found.': { message: 'Student više nije član ove grupe.', reason: 'memberNotFound' },
  'Group name is required.': { message: 'Naziv grupe je obavezan.' },
  'Group name cannot have leading or trailing whitespace.': { message: 'Naziv grupe ne sme počinjati ni završavati se razmakom.' },
  'Group name cannot contain control characters.': { message: 'Naziv grupe sadrži nedozvoljene znakove.' },
  'Invalid user ID.': { message: 'ID studenta nije ispravan.' },
  'Student account is not active.': { message: 'Nalog studenta nije aktivan.' },
  'User is not an active student in this course.': { message: 'Korisnik nije aktivan student ovog kursa.' },
}

const defaultMessages: Record<Acc06ErrorKind, string> = {
  badRequest: 'Zahtev nije ispravan.',
  validation: 'Podaci nisu ispravni.',
  unauthorized: 'Sesija je istekla. Prijavi se ponovo.',
  forbidden: 'Nemaš dozvolu za ovu radnju.',
  notFound: 'Kurs ili grupa nisu dostupni.',
  conflict: 'Izmena nije moguća u trenutnom stanju.',
  network: 'API nije dostupan. Pokušaj ponovo.',
  unknown: 'Zahtev nije uspeo. Pokušaj ponovo.',
}

function kindOf(status: number): Acc06ErrorKind {
  switch (status) {
    case 400: return 'badRequest'
    case 401: return 'unauthorized'
    case 403: return 'forbidden'
    case 404: return 'notFound'
    case 409: return 'conflict'
    case 422: return 'validation'
    default: return 'unknown'
  }
}

async function errorFrom(response: Response): Promise<Acc06Error> {
  const kind = kindOf(response.status)
  const problem: unknown = await response.json().catch(() => null)
  const detail = (problem as { detail?: unknown } | null)?.detail
  const known = typeof detail === 'string' ? knownDetails[detail] : undefined

  return new Acc06Error(kind, known?.message ?? defaultMessages[kind], known?.reason ?? null, response.status)
}

/** Any failure as an Acc06Error, so the UI only ever shows the safe messages above. */
export function toAcc06Error(error: unknown): Acc06Error {
  if (error instanceof Acc06Error) return error
  if (error instanceof NetworkError) return new Acc06Error('network', defaultMessages.network)
  return new Acc06Error('unknown', defaultMessages.unknown)
}

async function call(send: Send, path: string, init: RequestInit = {}): Promise<Response> {
  const headers = new Headers(init.headers)
  if (init.body !== undefined) headers.set('Content-Type', 'application/json')

  let response: Response
  try {
    response = await send(path, { ...init, headers, cache: 'no-store' })
  } catch (error) {
    throw toAcc06Error(error)
  }

  if (!response.ok) throw await errorFrom(response)
  return response
}

const coursePath = (courseId: string) => `/api/courses/${encodeURIComponent(courseId)}`
const groupsPath = (courseId: string) => `${coursePath(courseId)}/groups`
const membersPath = (courseId: string, groupId: string) =>
  `${groupsPath(courseId)}/${encodeURIComponent(groupId)}/members`

/** ACC-01: the courses the signed-in user may view, filtered by the server. */
export async function listCourses(send: Send, signal?: AbortSignal): Promise<Course[]> {
  return (await call(send, '/api/courses', { signal })).json()
}

export async function listGroups(send: Send, courseId: string, signal?: AbortSignal): Promise<Group[]> {
  return (await call(send, groupsPath(courseId), { signal })).json()
}

export async function createGroup(send: Send, courseId: string, name: string, signal?: AbortSignal): Promise<Group> {
  const response = await call(send, groupsPath(courseId), {
    method: 'POST',
    body: JSON.stringify({ name }),
    signal,
  })
  return response.json()
}

export async function listMembers(
  send: Send, courseId: string, groupId: string, signal?: AbortSignal,
): Promise<GroupMember[]> {
  return (await call(send, membersPath(courseId, groupId), { signal })).json()
}

export async function addMember(
  send: Send, courseId: string, groupId: string, studentId: string, signal?: AbortSignal,
): Promise<GroupMember> {
  const response = await call(send, membersPath(courseId, groupId), {
    method: 'POST',
    body: JSON.stringify({ userId: studentId }),
    signal,
  })
  return response.json()
}

export async function removeMember(
  send: Send, courseId: string, groupId: string, studentId: string, signal?: AbortSignal,
): Promise<void> {
  await call(send, `${membersPath(courseId, groupId)}/${encodeURIComponent(studentId)}`, {
    method: 'DELETE',
    signal,
  })
}

export async function listVisibleMaterials(send: Send, courseId: string, signal?: AbortSignal): Promise<Material[]> {
  return (await call(send, `${coursePath(courseId)}/materials`, { signal })).json()
}

export async function readMaterial(send: Send, material: Material, signal?: AbortSignal): Promise<Material> {
  const path = `/api/materials/${encodeURIComponent(material.type)}/${encodeURIComponent(material.materialId)}`
  return (await call(send, path, { signal })).json()
}

const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

/** Input help only; the server decides whether the account is an active student of the course. */
export function isAccountId(value: string): boolean {
  return guidPattern.test(value) && value !== '00000000-0000-0000-0000-000000000000'
}
