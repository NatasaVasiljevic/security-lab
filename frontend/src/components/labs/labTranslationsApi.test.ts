import { afterEach, describe, expect, it, vi } from 'vitest'
import { addTranslation, TRANSLATION_LANGUAGE } from '../../api/labTranslations'
import { TEST_USER_HEADER } from '../../api/labs'

const LAB = '7d3f1c2a-5b8e-4c1d-9a6f-2e4b8c0d1a11'
const REVISION = 'b2c4e6a8-1d3f-4a5b-8c7d-9e0f1a2b3c01'
const INPUT = { title: 'Secure configuration', description: 'Find insecure settings.', instructions: '1. Open the file.' }

function reply(status: number, body?: unknown) {
  return vi.fn().mockResolvedValue(new Response(body === undefined ? null : JSON.stringify(body), { status }))
}

afterEach(() => {
  vi.unstubAllGlobals()
})

describe('LAB-07 addTranslation', () => {
  it('šalje POST na Laninu rutu, samo engleski, sa sesijom i bez test identiteta', async () => {
    const fetchMock = reply(201, { revisionId: REVISION, language: 'en', ...INPUT })
    vi.stubGlobal('fetch', fetchMock)

    const outcome = await addTranslation(LAB, REVISION, INPUT)

    expect(outcome).toEqual({ kind: 'added', revisionId: REVISION })
    const [url, init] = fetchMock.mock.calls[0]
    expect(url).toBe(`/api/laboratories/${LAB}/revisions/${REVISION}/translations`)
    expect(init.method).toBe('POST')
    expect(init.credentials).toBe('same-origin')
    expect(init.headers[TEST_USER_HEADER]).toBeUndefined()
    expect(JSON.parse(init.body)).toEqual({ language: TRANSLATION_LANGUAGE, ...INPUT })
    expect(TRANSLATION_LANGUAGE).toBe('en')
  })

  it('student ili nastavnik koji nije autor: 403', async () => {
    vi.stubGlobal('fetch', reply(403, { code: 'FORBIDDEN' }))
    expect((await addTranslation(LAB, REVISION, INPUT)).kind).toBe('forbidden')
  })

  it('bez sesije 401, revizija druge laboratorije 404', async () => {
    vi.stubGlobal('fetch', reply(401, { title: 'Unauthenticated' }))
    expect((await addTranslation(LAB, REVISION, INPUT)).kind).toBe('unauthenticated')

    vi.stubGlobal('fetch', reply(404, { code: 'NOT_FOUND' }))
    expect((await addTranslation(LAB, REVISION, INPUT)).kind).toBe('notFound')
  })

  it('objavljena revizija (409 REVISION_NOT_DRAFT) ima svoj ishod', async () => {
    vi.stubGlobal('fetch', reply(409, { code: 'REVISION_NOT_DRAFT', message: 'Revision is not a draft.' }))
    expect(await addTranslation(LAB, REVISION, INPUT)).toEqual({ kind: 'notDraft' })

    vi.stubGlobal('fetch', reply(409, { code: 'CONFLICT' }))
    expect((await addTranslation(LAB, REVISION, INPUT)).kind).toBe('conflict')
  })

  it('400 sa poznatim kodom daje našu poruku, bez teksta sa servera', async () => {
    vi.stubGlobal('fetch', reply(400, { code: 'INVALID_TITLE', message: 'Title must not be empty.' }))
    const outcome = await addTranslation(LAB, REVISION, { ...INPUT, title: '' })
    expect(outcome.kind).toBe('invalid')
    expect(JSON.stringify(outcome)).not.toContain('Title must not be empty')
  })

  it('greška mreže ne baca izuzetak, nego vraća ishod', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('offline')))
    expect(await addTranslation(LAB, REVISION, INPUT)).toEqual({ kind: 'error' })
  })
})
