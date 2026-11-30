import { call, Team21ApiError, toTeam21Error } from './team21Http'
import type { ErrorCatalog, Send, Team21ErrorKind } from './team21Http'

/**
 * ACC-06 API client over the shared Team 21 transport (session cookie, CSRF, 401 sign-out).
 * Courses come from the ACC-01 client in ./courses. The server decides every right; UI checks are
 * convenience only.
 */
export type { Send }
export { Team21ApiError as Acc06Error, toTeam21Error as toAcc06Error }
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

export async function listGroups(send: Send, courseId: string, signal?: AbortSignal): Promise<Group[]> {
  return (await call(send, groupsPath(courseId), { signal }, catalog)).json()
}

export async function createGroup(send: Send, courseId: string, name: string, signal?: AbortSignal): Promise<Group> {
  const response = await call(send, groupsPath(courseId), {
    method: 'POST',
    body: JSON.stringify({ name }),
    signal,
  }, catalog)
  return response.json()
}

export async function listMembers(
  send: Send, courseId: string, groupId: string, signal?: AbortSignal,
): Promise<GroupMember[]> {
  return (await call(send, membersPath(courseId, groupId), { signal }, catalog)).json()
}

export async function addMember(
  send: Send, courseId: string, groupId: string, studentId: string, signal?: AbortSignal,
): Promise<GroupMember> {
  const response = await call(send, membersPath(courseId, groupId), {
    method: 'POST',
    body: JSON.stringify({ userId: studentId }),
    signal,
  }, catalog)
  return response.json()
}

export async function removeMember(
  send: Send, courseId: string, groupId: string, studentId: string, signal?: AbortSignal,
): Promise<void> {
  await call(send, `${membersPath(courseId, groupId)}/${encodeURIComponent(studentId)}`, {
    method: 'DELETE',
    signal,
  }, catalog)
}

export async function listVisibleMaterials(send: Send, courseId: string, signal?: AbortSignal): Promise<Material[]> {
  return (await call(send, `${coursePath(courseId)}/materials`, { signal }, catalog)).json()
}

export async function readMaterial(send: Send, material: Material, signal?: AbortSignal): Promise<Material> {
  const path = `/api/materials/${encodeURIComponent(material.type)}/${encodeURIComponent(material.materialId)}`
  return (await call(send, path, { signal }, catalog)).json()
}

const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

/** Input help only; the server decides whether the account is an active student of the course. */
export function isAccountId(value: string): boolean {
  return guidPattern.test(value) && value !== '00000000-0000-0000-0000-000000000000'
}
