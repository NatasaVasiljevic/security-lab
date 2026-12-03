import { describe, expect, it } from 'vitest'
import { createCourse, getCourse, listCourses } from './courses'
import { addMember, createGroup, listGroups, listMembers, listVisibleMaterials, readMaterial } from './acc06'
import type { Send, Team21Result } from './team21Http'

// BL-M2-04: every Team 21 JSON endpoint checks the answer against the backend contract (CourseDto,
// GroupDto, GroupMemberDto, MaterialResponse) before it becomes data. Payloads follow the server's JSON:
// camelCase, Guid and DateTime as strings, statuses as enum names.

const courseId = '21000000-0000-0000-0000-000000000001'
const groupId = 'a0000000-0000-0000-0000-00000000000a'
const student = '00000000-0000-0000-0000-00000000000a'

const course = {
  id: courseId, code: 'OIB-2026', name: 'OIB', description: '', status: 'Active',
  createdAt: '2026-11-01T00:00:00Z', archivedAt: null,
}
const group = { id: groupId, courseId, name: 'Grupa A', status: 'Active' }
const member = { id: 'b0000000-0000-0000-0000-000000000001', groupId, userId: student, joinedAt: '2026-11-30T10:00:00Z' }
const material = { type: 'Assignment', materialId: 'd0000000-0000-0000-0000-00000000000a' }

const answering = (status: number, body: unknown): Send => async () =>
  new Response(body === undefined ? 'not json' : JSON.stringify(body), { status })

const INVALID = 'API je vratio neispravne podatke.'
const UNCONFIRMED = 'Server nije potvrdio izmenu. Osveži prikaz i proveri trenutno stanje pre nego što pokušaš ponovo.'

type Endpoint = {
  name: string
  call: (send: Send) => Promise<Team21Result<unknown>>
  valid: unknown
  status: number
  changes: boolean
}

// Every JSON-returning Team 21 API function, with one valid answer each
const endpoints: Endpoint[] = [
  { name: 'listCourses', call: send => listCourses(send), valid: [course], status: 200, changes: false },
  { name: 'getCourse', call: send => getCourse(send, courseId), valid: course, status: 200, changes: false },
  {
    name: 'createCourse', call: send => createCourse(send, { code: 'OIB-2026', name: 'OIB' }),
    valid: course, status: 201, changes: true,
  },
  { name: 'listGroups', call: send => listGroups(send, courseId), valid: [group], status: 200, changes: false },
  { name: 'createGroup', call: send => createGroup(send, courseId, 'Grupa A'), valid: group, status: 201, changes: true },
  { name: 'listMembers', call: send => listMembers(send, courseId, groupId), valid: [member], status: 200, changes: false },
  { name: 'addMember', call: send => addMember(send, courseId, groupId, student), valid: member, status: 201, changes: true },
  { name: 'listVisibleMaterials', call: send => listVisibleMaterials(send, courseId), valid: [material], status: 200, changes: false },
  { name: 'readMaterial', call: send => readMaterial(send, material), valid: material, status: 200, changes: false },
]

describe('every JSON endpoint applies its validator', () => {
  it.each(endpoints)('$name accepts its valid answer unchanged', async ({ call, valid, status }) => {
    expect(await call(answering(status, valid))).toEqual({ ok: true, data: valid })
  })

  // An object where an array is required, an array where an object is required, null and unreadable text
  it.each(endpoints)('$name rejects a wrongly shaped answer without showing it', async ({ call, valid, status, changes }) => {
    const wrong = Array.isArray(valid) ? { items: valid } : [valid]

    for (const body of [wrong, null, undefined]) {
      const result = await call(answering(status, body))

      expect(result).toEqual({
        ok: false,
        error: {
          kind: 'invalidResponse',
          message: changes ? UNCONFIRMED : INVALID,
          reason: changes ? 'unconfirmed' : null,
          status,
        },
      })
    }
  })
})

describe('contract details', () => {
  const read = async (call: (send: Send) => Promise<Team21Result<unknown>>, body: unknown) =>
    (await call(answering(200, body))).ok

  it('accepts valid empty lists', async () => {
    expect(await listCourses(answering(200, []))).toEqual({ ok: true, data: [] })
    expect(await listGroups(answering(200, []), courseId)).toEqual({ ok: true, data: [] })
    expect(await listMembers(answering(200, []), courseId, groupId)).toEqual({ ok: true, data: [] })
    expect(await listVisibleMaterials(answering(200, []), courseId)).toEqual({ ok: true, data: [] })
  })

  it('accepts the nullable course fields and an archived course', async () => {
    const archived = { ...course, description: null, status: 'Archived', archivedAt: '2026-11-20T00:00:00Z' }

    expect(await read(send => getCourse(send, courseId), archived)).toBe(true)
  })

  it('ignores harmless extra properties of a compatible server version', async () => {
    const result = await getCourse(answering(200, { ...course, credits: 6 }), courseId)

    expect(result).toEqual({ ok: true, data: { ...course, credits: 6 } })
    expect(await read(send => listGroups(send, courseId), [{ ...group, memberCount: 3 }])).toBe(true)
  })

  it('accepts a material type the client does not know yet', async () => {
    expect(await read(send => listVisibleMaterials(send, courseId), [{ ...material, type: 'Video' }])).toBe(true)
  })

  it.each([
    ['a missing field', { ...course, code: undefined }],
    ['a number for a string', { ...course, name: 42 }],
    ['an unknown status', { ...course, status: 'Deleted' }],
    ['a lowercase status', { ...course, status: 'active' }],
    ['a missing archivedAt', { ...course, archivedAt: undefined }],
    ['an object for a date', { ...course, createdAt: {} }],
  ])('rejects a course with %s', async (_, wrong) => {
    expect(await read(send => getCourse(send, courseId), wrong)).toBe(false)
  })

  it('rejects a whole list with one bad element instead of filtering it', async () => {
    const result = await listCourses(answering(200, [course, { ...course, id: null }]))

    expect(result.ok).toBe(false)
  })

  it.each([
    ['group without courseId', (send: Send) => listGroups(send, courseId), [{ ...group, courseId: undefined }]],
    ['group with an invalid status', (send: Send) => listGroups(send, courseId), [{ ...group, status: 'Deleted' }]],
    ['group list with null', (send: Send) => listGroups(send, courseId), [group, null]],
    ['member with a numeric userId', (send: Send) => listMembers(send, courseId, groupId), [{ ...member, userId: 7 }]],
    ['member without joinedAt', (send: Send) => listMembers(send, courseId, groupId), [{ ...member, joinedAt: undefined }]],
    ['material with a numeric id', (send: Send) => listVisibleMaterials(send, courseId), [{ ...material, materialId: 1 }]],
    ['material without a type', (send: Send) => readMaterial(send, material), { materialId: material.materialId }],
  ])('rejects a %s', async (_, call, wrong) => {
    expect(await read(call, wrong)).toBe(false)
  })
})
