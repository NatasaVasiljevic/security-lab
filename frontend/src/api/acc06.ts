import { callJson, callNoContent } from './team21Http'
import type { ErrorCatalog, Send, Team21ApiError, Team21ErrorKind, Team21Result } from './team21Http'

/**
 * ACC-06 API client over the shared Team 21 transport (session cookie, CSRF, 401 sign-out). Every
 * function resolves to a Team21Result and never throws for an expected failure.
 * Courses come from the ACC-01 client in ./courses. The server decides every right; UI checks are
 * convenience only.
 */
export type { Send, Team21Result }
export type Acc06Error = Team21ApiError
export type Acc06ErrorKind = Team21ErrorKind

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

// Reasons the UI reacts to, each only with the status the server sends it with
const catalog: ErrorCatalog = {
  details: new Map([
    ['A group with this name already exists in the course.', { message: 'Grupa sa tim nazivom već postoji u kursu.', status: 409 }],
    ['Course is archived.', { message: 'Kurs je arhiviran, izmene nisu dozvoljene.', reason: 'courseArchived', status: 409 }],
    ['Group is archived.', { message: 'Grupa je arhivirana, izmene nisu dozvoljene.', reason: 'groupArchived', status: 409 }],
    ['Student is already a member of this group.', { message: 'Student je već član ove grupe.', status: 409 }],
    ['Group member not found.', { message: 'Student više nije član ove grupe.', reason: 'memberNotFound', status: 404 }],
    ['Group name is required.', { message: 'Naziv grupe je obavezan.', status: 422 }],
    ['Group name cannot exceed 100 characters.', { message: 'Naziv grupe ne sme biti duži od 100 znakova.', status: 422 }],
    ['Group name cannot have leading or trailing whitespace.', { message: 'Naziv grupe ne sme počinjati ni završavati se razmakom.', status: 422 }],
    ['Group name cannot contain control characters.', { message: 'Naziv grupe sadrži nedozvoljene znakove.', status: 422 }],
    ['Invalid user ID.', { message: 'ID studenta nije ispravan.', status: 422 }],
    ['Student account is not active.', { message: 'Nalog studenta nije aktivan.', status: 422 }],
    ['User is not an active student in this course.', { message: 'Korisnik nije aktivan student ovog kursa.', status: 422 }],
  ]),
  fallback: { notFound: 'Kurs ili grupa nisu dostupni.' },
}

const coursePath = (courseId: string) => `/api/courses/${encodeURIComponent(courseId)}`
const groupsPath = (courseId: string) => `${coursePath(courseId)}/groups`
const membersPath = (courseId: string, groupId: string) =>
  `${groupsPath(courseId)}/${encodeURIComponent(groupId)}/members`

export function listGroups(send: Send, courseId: string, signal?: AbortSignal): Promise<Team21Result<Group[]>> {
  return callJson<Group[]>(send, groupsPath(courseId), { signal }, catalog)
}

export function createGroup(send: Send, courseId: string, name: string, signal?: AbortSignal): Promise<Team21Result<Group>> {
  return callJson<Group>(send, groupsPath(courseId), {
    method: 'POST',
    body: JSON.stringify({ name }),
    signal,
  }, catalog)
}

export function listMembers(
  send: Send, courseId: string, groupId: string, signal?: AbortSignal,
): Promise<Team21Result<GroupMember[]>> {
  return callJson<GroupMember[]>(send, membersPath(courseId, groupId), { signal }, catalog)
}

export function addMember(
  send: Send, courseId: string, groupId: string, studentId: string, signal?: AbortSignal,
): Promise<Team21Result<GroupMember>> {
  return callJson<GroupMember>(send, membersPath(courseId, groupId), {
    method: 'POST',
    body: JSON.stringify({ userId: studentId }),
    signal,
  }, catalog)
}

export function removeMember(
  send: Send, courseId: string, groupId: string, studentId: string, signal?: AbortSignal,
): Promise<Team21Result<void>> {
  return callNoContent(send, `${membersPath(courseId, groupId)}/${encodeURIComponent(studentId)}`, {
    method: 'DELETE',
    signal,
  }, catalog)
}

export function listVisibleMaterials(send: Send, courseId: string, signal?: AbortSignal): Promise<Team21Result<Material[]>> {
  return callJson<Material[]>(send, `${coursePath(courseId)}/materials`, { signal }, catalog)
}

export function readMaterial(send: Send, material: Material, signal?: AbortSignal): Promise<Team21Result<Material>> {
  const path = `/api/materials/${encodeURIComponent(material.type)}/${encodeURIComponent(material.materialId)}`
  return callJson<Material>(send, path, { signal }, catalog)
}

const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

/** Input help only; the server decides whether the account is an active student of the course. */
export function isAccountId(value: string): boolean {
  return guidPattern.test(value) && value !== '00000000-0000-0000-0000-000000000000'
}