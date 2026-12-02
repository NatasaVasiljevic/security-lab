import { callJson, callNoContent } from './team21Http'
import type { ErrorCatalog, Send, Team21ApiError, Team21ErrorKind, Team21Result } from './team21Http'
import { arrayOf, isRecord, isString, oneOf } from './team21Validation'
import type { Validator } from './team21Validation'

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

// The DTOs as the server sends them: GroupDto, GroupMemberDto and MaterialResponse (camelCase; Guid
// and DateTime as strings; a status is the enum name). A material type is the MaterialType name; any
// string is accepted, so a type added on the server is not a broken answer here.
export const isGroup: Validator<Group> = (value): value is Group =>
  isRecord(value)
  && isString(value.id)
  && isString(value.courseId)
  && isString(value.name)
  && oneOf('Active', 'Archived')(value.status)

export const isGroupMember: Validator<GroupMember> = (value): value is GroupMember =>
  isRecord(value)
  && isString(value.id)
  && isString(value.groupId)
  && isString(value.userId)
  && isString(value.joinedAt)

export const isMaterial: Validator<Material> = (value): value is Material =>
  isRecord(value)
  && isString(value.type)
  && isString(value.materialId)

const isGroupList = arrayOf(isGroup)
const isMemberList = arrayOf(isGroupMember)
const isMaterialList = arrayOf(isMaterial)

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
    // GroupService (BL-M2-01): a dependency is down, or a save got no answer and may have happened
    ['Group management is temporarily unavailable.', {
      message: 'Upravljanje grupama je privremeno nedostupno. Pokušaj ponovo kasnije.',
      status: 503,
    }],
    ['The group change could not be confirmed.', {
      message: 'Izmena grupe nije potvrđena. Osveži prikaz i proveri trenutno stanje pre nego što pokušaš ponovo.',
      reason: 'unconfirmed',
      status: 503,
    }],
    // MaterialVisibilityService answers a dependency failure with 500
    ['Material visibility is temporarily unavailable.', {
      message: 'Vidljivost materijala trenutno nije dostupna. Pokušaj ponovo kasnije.',
      status: 500,
    }],
  ]),
  fallback: { notFound: 'Kurs ili grupa nisu dostupni.' },
}

const coursePath = (courseId: string) => `/api/courses/${encodeURIComponent(courseId)}`
const groupsPath = (courseId: string) => `${coursePath(courseId)}/groups`
const membersPath = (courseId: string, groupId: string) =>
  `${groupsPath(courseId)}/${encodeURIComponent(groupId)}/members`

export function listGroups(send: Send, courseId: string, signal?: AbortSignal): Promise<Team21Result<Group[]>> {
  return callJson(send, groupsPath(courseId), { signal }, catalog, isGroupList)
}

export function createGroup(send: Send, courseId: string, name: string, signal?: AbortSignal): Promise<Team21Result<Group>> {
  return callJson(send, groupsPath(courseId), {
    method: 'POST',
    body: JSON.stringify({ name }),
    signal,
  }, catalog, isGroup)
}

export function listMembers(
  send: Send, courseId: string, groupId: string, signal?: AbortSignal,
): Promise<Team21Result<GroupMember[]>> {
  return callJson(send, membersPath(courseId, groupId), { signal }, catalog, isMemberList)
}

export function addMember(
  send: Send, courseId: string, groupId: string, studentId: string, signal?: AbortSignal,
): Promise<Team21Result<GroupMember>> {
  return callJson(send, membersPath(courseId, groupId), {
    method: 'POST',
    body: JSON.stringify({ userId: studentId }),
    signal,
  }, catalog, isGroupMember)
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
  return callJson(send, `${coursePath(courseId)}/materials`, { signal }, catalog, isMaterialList)
}

export function readMaterial(send: Send, material: Material, signal?: AbortSignal): Promise<Team21Result<Material>> {
  const path = `/api/materials/${encodeURIComponent(material.type)}/${encodeURIComponent(material.materialId)}`
  return callJson(send, path, { signal }, catalog, isMaterial)
}

const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

/** Input help only; the server decides whether the account is an active student of the course. */
export function isAccountId(value: string): boolean {
  return guidPattern.test(value) && value !== '00000000-0000-0000-0000-000000000000'
}