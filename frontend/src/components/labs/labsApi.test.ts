import { afterEach, describe, expect, it, vi } from 'vitest'
import { createLab, getLabContent, LABS_BASE_PATH, parseLanguage, renameLab, TEST_USER_HEADER, USE_FAKE_LAB_CONTENT } from '../../api/labs'
import { DEMO_LAB_ID, FAKE_DEMO_SESSION, fakeLabContentResponse, fakeSessionFor } from '../../api/fakeLabContent'

const teacher = { id: 'marko', role: 'Teacher' } as const
const student = { id: 'ana', role: 'Student' } as const

function reply(status: number, body?: unknown) {
  return vi.fn().mockResolvedValue(new Response(body === undefined ? null : JSON.stringify(body), { status }))
}

afterEach(() => {
  vi.unstubAllGlobals()
})

describe('LAB-01 createLab', () => {
  it('šalje samo naslov, bez ID-ja, na serversku putanju', async () => {
    const fetchMock = reply(201, { id: 'server-id' })
    vi.stubGlobal('fetch', fetchMock)

    const outcome = await createLab('Nova laboratorija', 'course-123', teacher)

    expect(outcome).toEqual({ kind: 'created', id: 'server-id' })
    const [url, init] = fetchMock.mock.calls[0]
    expect(url).toBe(`${LABS_BASE_PATH}/`)
    expect(init.method).toBe('POST')
    expect(JSON.parse(init.body)).toEqual({ title: 'Nova laboratorija', courseId: 'course-123' })
    expect(init.headers[TEST_USER_HEADER]).toBe('marko:Teacher')
  })

  it('bez izabranog korisnika ne šalje test identitet', async () => {
    const fetchMock = reply(401)
    vi.stubGlobal('fetch', fetchMock)

    const outcome = await createLab('Naslov', 'course-123', null)

    expect(outcome.kind).toBe('unauthenticated')
    expect(fetchMock.mock.calls[0][1].headers[TEST_USER_HEADER]).toBeUndefined()
  })

  it('student dobija 403 od servera i to se prikazuje kao zabrana', async () => {
    vi.stubGlobal('fetch', reply(403, { title: 'Access denied', traceId: 'abc-123' }))
    expect(await createLab('Naslov', 'course-123', student)).toEqual({ kind: 'forbidden', requestId: 'abc-123' })
  })

  it('400 sa poznatim kodom daje našu poruku', async () => {
    vi.stubGlobal('fetch', reply(400, { code: 'INVALID_TITLE' }))
    const outcome = await createLab('x'.repeat(201), 'course-123', teacher)
    expect(outcome.kind).toBe('invalid')
    expect(outcome.kind === 'invalid' && outcome.messages[0]).toContain('najviše 200 znakova')
  })

  it('400 ne prikazuje proizvoljan tekst sa servera', async () => {
    vi.stubGlobal('fetch', reply(400, { code: 'SQL error near users table', detail: 'stack trace' }))
    const outcome = await createLab('Naslov', 'course-123', teacher)
    expect(outcome).toEqual({ kind: 'invalid', messages: ['Unos nije ispravan.'], requestId: undefined })
  })

  it('501 iz LAB-01 kostura i greška mreže imaju svoje ishode', async () => {
    vi.stubGlobal('fetch', reply(501))
    expect((await createLab('Naslov', 'course-123', teacher)).kind).toBe('notImplemented')

    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('offline')))
    expect((await createLab('Naslov', 'course-123', teacher)).kind).toBe('error')
  })
})

describe('LAB-01 createLab: kodovi grešaka sa servera', () => {
  it('INVALID_COURSE i INVALID_BODY daju naše poruke, bez teksta sa servera', async () => {
    vi.stubGlobal('fetch', reply(400, { code: 'INVALID_COURSE', message: 'courseId is required' }))
    const course = await createLab('Naslov', '', teacher)
    expect(course).toEqual({ kind: 'invalid', messages: ['Izaberite kurs za laboratoriju.'], requestId: undefined })

    vi.stubGlobal('fetch', reply(400, { code: 'INVALID_BODY', message: 'Request body is invalid.' }))
    const body = await createLab('Naslov', 'course-123', teacher)
    expect(body.kind === 'invalid' && body.messages[0]).toContain('Zahtev nije ispravan')
    expect(JSON.stringify(body)).not.toContain('Request body is invalid')
  })
})

describe('LAB-01 prava prijava (podrazumevano, bez test korisnika)', () => {
  it('kreiranje i promena naslova nose samo kolačić sesije, bez X-Test-User', async () => {
    const fetchMock = reply(201, { id: 'server-id' })
    vi.stubGlobal('fetch', fetchMock)
    await createLab('Naslov', 'course-123', null)

    const renameMock = reply(200, { id: 'server-id', title: 'Novi' })
    vi.stubGlobal('fetch', renameMock)
    await renameLab('server-id', 'Novi', null)

    for (const [, init] of [fetchMock.mock.calls[0], renameMock.mock.calls[0]]) {
      expect(init.credentials).toBe('same-origin')
      expect(init.headers[TEST_USER_HEADER]).toBeUndefined()
    }
  })
})

describe('LAB-01 renameLab', () => {
  const labId = '7d3f1c2a-5b8e-4c1d-9a6f-2e4b8c0d1a11'

  it('šalje PATCH sa samo novim naslovom, a ID ostaje onaj sa servera', async () => {
    const fetchMock = reply(200, { id: labId, courseId: 'c1', title: 'Novi naslov', status: 'Draft' })
    vi.stubGlobal('fetch', fetchMock)

    const outcome = await renameLab(labId, 'Novi naslov', teacher)

    expect(outcome).toEqual({ kind: 'renamed', id: labId, title: 'Novi naslov' })
    const [url, init] = fetchMock.mock.calls[0]
    expect(url).toBe(`${LABS_BASE_PATH}/${labId}/title`)
    expect(init.method).toBe('PATCH')
    expect(JSON.parse(init.body)).toEqual({ title: 'Novi naslov' })
    expect(init.credentials).toBe('same-origin')
  })

  it('tuđa ili nepostojeća laboratorija (404), student (403) i loš naslov (400)', async () => {
    vi.stubGlobal('fetch', reply(404, { code: 'NOT_FOUND', message: 'Laboratory not found.' }))
    expect((await renameLab(labId, 'Naslov', teacher)).kind).toBe('notFound')

    vi.stubGlobal('fetch', reply(403, { title: 'Access denied' }))
    expect((await renameLab(labId, 'Naslov', student)).kind).toBe('forbidden')

    vi.stubGlobal('fetch', reply(400, { code: 'INVALID_TITLE' }))
    expect((await renameLab(labId, '', teacher)).kind).toBe('invalid')
  })

  it('greška mreže i neočekivan odgovor ne bacaju izuzetak, nego vraćaju ishod', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('offline')))
    expect((await renameLab(labId, 'Naslov', teacher)).kind).toBe('error')

    vi.stubGlobal('fetch', reply(200, { unexpected: true }))
    expect((await renameLab(labId, 'Naslov', teacher)).kind).toBe('error')
  })
})

describe('LAB-07 getLabContent (pravi endpoint)', () => {
  const labId = '7d3f1c2a-5b8e-4c1d-9a6f-2e4b8c0d1a11'
  const content = (language: string, title: string) => ({
    revisionId: 'b2c4e6a8-1d3f-4a5b-8c7d-9e0f1a2b3c01',
    evaluatorVersion: 'config-check 1.0',
    language,
    title,
    description: 'Opis',
    instructions: 'Uputstvo',
  })

  it('fake sadržaj je isključen dok se izričito ne uključi', () => {
    expect(USE_FAKE_LAB_CONTENT).toBe(false)
  })

  it('gađa /content?lang=, nosi sesiju (kolačić) i NE šalje X-Test-User', async () => {
    const fetchMock = reply(200, content('sr', 'Naslov'))
    vi.stubGlobal('fetch', fetchMock)

    await getLabContent(labId, 'sr', student)

    const [url, init] = fetchMock.mock.calls[0]
    expect(url).toBe(`${LABS_BASE_PATH}/${labId}/content?lang=sr`)
    expect(init.credentials).toBe('same-origin')
    expect(init.headers[TEST_USER_HEADER]).toBeUndefined()
  })

  it('sr i en imaju istu reviziju i isti evaluator, a različit tekst', async () => {
    vi.stubGlobal('fetch', reply(200, content('sr', 'Bezbedna konfiguracija')))
    const sr = await getLabContent(labId, 'sr', null)
    vi.stubGlobal('fetch', reply(200, content('en', 'Secure configuration')))
    const en = await getLabContent(labId, 'en', null)
    if (sr.kind !== 'ok' || en.kind !== 'ok') throw new Error('očekivan uspeh')

    expect(en.content.revisionId).toBe(sr.content.revisionId)
    expect(en.content.evaluatorVersion).toBe(sr.content.evaluatorVersion)
    expect(en.content.title).not.toBe(sr.content.title)
    expect(en.usedFallback).toBe(false)
  })

  it('ako engleski prevod ne postoji, server vraća srpski i to je označeno', async () => {
    vi.stubGlobal('fetch', reply(200, content('sr', 'Naslov')))
    const outcome = await getLabContent(labId, 'en', null)
    if (outcome.kind !== 'ok') throw new Error('očekivan uspeh')
    expect(outcome.content.language).toBe('sr')
    expect(outcome.usedFallback).toBe(true)
  })

  it('bez sesije 401, bez prava ili nepostojeća 404, loš jezik 400 INVALID_LANGUAGE', async () => {
    vi.stubGlobal('fetch', reply(401, { title: 'Unauthenticated' }))
    expect((await getLabContent(labId, 'sr', null)).kind).toBe('unauthenticated')

    vi.stubGlobal('fetch', reply(404, { code: 'NOT_FOUND' }))
    expect((await getLabContent(labId, 'sr', null)).kind).toBe('notFound')

    vi.stubGlobal('fetch', reply(400, { code: 'INVALID_LANGUAGE' }))
    const invalid = await getLabContent(labId, 'xx', null)
    expect(invalid.kind === 'invalid' && invalid.messages[0]).toContain('Jezik nije podržan')
  })

  it('jezik iz LabContentView radi i kao broj (C# enum) i kao tekst', () => {
    expect(parseLanguage(0)).toBe('sr')
    expect(parseLanguage(1)).toBe('en')
    expect(parseLanguage('Sr')).toBe('sr')
    expect(parseLanguage('en')).toBe('en')
    expect(parseLanguage(2)).toBeNull()
    expect(parseLanguage('xx')).toBeNull()
  })
})

describe('LAB-07 FAKE režim bez servera', () => {
  it('bez izabranog test korisnika koristi demo sesiju, a izabran korisnik ima prednost', () => {
    expect(fakeSessionFor(null)).toEqual(FAKE_DEMO_SESSION)
    expect(fakeSessionFor(teacher)).toEqual(teacher)
  })

  it('demo sesija dobija sadržaj umesto 401', async () => {
    const res = await fakeLabContentResponse(DEMO_LAB_ID, 'en', fakeSessionFor(null))
    expect(res.status).toBe(200)
    expect((await res.json()).language).toBe('en')
  })

  it('sam fake server bez korisnika i dalje vraća 401', async () => {
    const res = await fakeLabContentResponse(DEMO_LAB_ID, 'sr', null)
    expect(res.status).toBe(401)
  })
})
