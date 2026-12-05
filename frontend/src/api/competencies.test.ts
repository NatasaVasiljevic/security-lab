import { afterEach, describe, expect, it, vi } from 'vitest'
import { apiFetch } from '../auth/apiClient'
import {
  addLaboratoryCompetency,
  loadCompetencyCatalog,
  loadLaboratoryCompetencies,
  removeLaboratoryCompetency,
  type Competency,
  type LaboratoryCompetencies,
} from './competencies'

const laboratoryId = '30000000-0000-0000-0000-000000000001'
const competencyId = '4b677e63-204f-4688-a0eb-a339c343f101'
const competency: Competency = { id: competencyId, name: 'Kontrola pristupa', description: null }
const laboratory: LaboratoryCompetencies = {
  laboratoryId,
  laboratoryTitle: 'Provera kontrole pristupa',
  canManage: true,
  competencies: [competency],
}

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

afterEach(() => {
  vi.unstubAllGlobals()
})

describe('PRG-04 competency API', () => {
  it('loads the laboratory title, server permission and links through the supplied session request', async () => {
    const signal = new AbortController().signal
    const request = vi.fn().mockResolvedValue(jsonResponse(laboratory))

    expect(await loadLaboratoryCompetencies(request, laboratoryId, signal)).toEqual({ ok: true, data: laboratory })
    expect(request).toHaveBeenCalledExactlyOnceWith(`/api/laboratories/${laboratoryId}/competencies`, {
      method: 'GET', cache: 'no-store', signal,
    })
    expect(request.mock.calls[0][1].headers).toBeUndefined()
    expect(request.mock.calls[0][1].body).toBeUndefined()
    expect(request.mock.calls[0][1].credentials).toBeUndefined()
  })

  it('loads the existing competency catalog without caching', async () => {
    const signal = new AbortController().signal
    const request = vi.fn().mockResolvedValue(jsonResponse({ competencies: [competency] }))

    expect(await loadCompetencyCatalog(request, signal)).toEqual({ ok: true, data: [competency] })
    expect(request).toHaveBeenCalledExactlyOnceWith('/api/competencies', {
      method: 'GET', cache: 'no-store', signal,
    })
  })

  it.each([201, 204])('adds an encoded link with PUT and handles bodyless %s without parsing JSON', async status => {
    const response = new Response(null, { status })
    const readJson = vi.spyOn(response, 'json')
    const request = vi.fn().mockResolvedValue(response)
    const signal = new AbortController().signal

    await expect(addLaboratoryCompetency(request, 'lab/a?x=1#part', 'skill/b?x=2#part', signal)).resolves.toEqual({
      ok: true, data: undefined,
    })
    expect(request).toHaveBeenCalledExactlyOnceWith(
      '/api/laboratories/lab%2Fa%3Fx%3D1%23part/competencies/skill%2Fb%3Fx%3D2%23part',
      { method: 'PUT', cache: 'no-store', signal },
    )
    expect(readJson).not.toHaveBeenCalled()
  })

  it('removes an encoded link with DELETE and handles 204 without parsing JSON', async () => {
    const response = new Response(null, { status: 204 })
    const readJson = vi.spyOn(response, 'json')
    const request = vi.fn().mockResolvedValue(response)

    await expect(removeLaboratoryCompetency(request, 'lab/a', 'skill/b')).resolves.toEqual({ ok: true, data: undefined })
    expect(request).toHaveBeenCalledExactlyOnceWith('/api/laboratories/lab%2Fa/competencies/skill%2Fb', {
      method: 'DELETE', cache: 'no-store', signal: undefined,
    })
    expect(readJson).not.toHaveBeenCalled()
  })

  it('delegates same-origin cookies and session invalidation to the authenticated request wrapper', async () => {
    const fetchMock = vi.fn().mockResolvedValue(jsonResponse({ code: 'session_invalid' }, 401))
    vi.stubGlobal('fetch', fetchMock)
    const onUnauthorized = vi.fn()
    const request = vi.fn((input: RequestInfo | URL, init?: RequestInit) => apiFetch(input, init, onUnauthorized))

    await expect(loadLaboratoryCompetencies(request, laboratoryId)).resolves.toMatchObject({
      ok: false, error: { status: 401, message: 'Sesija je istekla. Prijavite se ponovo.' },
    })
    expect(onUnauthorized).toHaveBeenCalledOnce()
    expect(fetchMock.mock.calls[0][1].credentials).toBe('same-origin')
    expect(fetchMock.mock.calls[0][1].headers).toBeUndefined()
  })

  it.each([401, 403, 404, 503])('maps HTTP %s to a safe local error without reading server details', async status => {
    const response = jsonResponse({ error: 'private_database_secret', detail: 'private exception' }, status)
    const readJson = vi.spyOn(response, 'json')
    const request = vi.fn().mockResolvedValue(response)

    const result = await loadLaboratoryCompetencies(request, laboratoryId)
    expect(result).toMatchObject({ ok: false, error: { status, code: 'http_error' } })
    expect(JSON.stringify(result)).not.toMatch(/private|secret|exception/)
    expect(readJson).not.toHaveBeenCalled()
  })

  it('does not distinguish missing laboratories from denied access in its displayed message', async () => {
    const denied = vi.fn().mockResolvedValue(jsonResponse({}, 403))
    const missing = vi.fn().mockResolvedValue(jsonResponse({}, 404))
    const error = { ok: false, error: { message: 'Laboratorija nije dostupna ili nemate pravo pristupa.' } }
    await expect(loadLaboratoryCompetencies(denied, laboratoryId)).resolves.toMatchObject(error)
    await expect(loadLaboratoryCompetencies(missing, laboratoryId)).resolves.toMatchObject(error)
  })

  it.each([addLaboratoryCompetency, removeLaboratoryCompetency])('maps an unavailable competency on %s', async changeLink => {
    const request = vi.fn().mockResolvedValue(jsonResponse({ error: 'competency_not_found', detail: 'private exception' }, 404))

    await expect(changeLink(request, laboratoryId, competency.id)).resolves.toEqual({
      ok: false,
      error: {
        status: 404,
        code: 'competency_not_found',
        message: 'Izabrana kompetencija više nije dostupna. Učitajte prikaz ponovo.',
      },
    })
  })

  it('replaces network exception text with a safe message', async () => {
    const request = vi.fn().mockRejectedValue(new TypeError('private network exception'))

    await expect(loadCompetencyCatalog(request)).resolves.toMatchObject({
      ok: false,
      error: { status: 0, code: 'network_error', message: 'Server nije dostupan. Proverite vezu i pokušajte ponovo.' },
    })
  })

  it.each([
    { ...laboratory, laboratoryId: 'another-laboratory' },
    { ...laboratory, laboratoryTitle: '' },
    { ...laboratory, canManage: 'true' },
    { ...laboratory, competencies: [{ ...competency, description: 123 }] },
  ])('rejects malformed laboratory data without using its contents', async body => {
    const request = vi.fn().mockResolvedValue(jsonResponse(body))

    await expect(loadLaboratoryCompetencies(request, laboratoryId)).resolves.toMatchObject({
      ok: false, error: { code: 'invalid_response', message: 'Server je vratio neočekivan odgovor za kompetencije.' },
    })
  })

  it('rejects malformed catalog JSON safely', async () => {
    const request = vi.fn().mockResolvedValue(new Response('private invalid response', { status: 200 }))

    await expect(loadCompetencyCatalog(request)).resolves.toMatchObject({
      ok: false, error: { code: 'invalid_response', message: 'Server je vratio neočekivan odgovor za kompetencije.' },
    })
  })

  it('does not call the request after its signal has already been aborted', async () => {
    const controller = new AbortController()
    controller.abort()
    const request = vi.fn()

    await expect(loadCompetencyCatalog(request, controller.signal)).resolves.toMatchObject({
      ok: false, error: { code: 'aborted' },
    })
    expect(request).not.toHaveBeenCalled()
  })

  it('preserves cancellation when the request aborts', async () => {
    const controller = new AbortController()
    const request = vi.fn((_input: RequestInfo | URL, _init?: RequestInit) => {
      controller.abort()
      return Promise.reject(new TypeError('Request aborted'))
    })

    await expect(loadCompetencyCatalog(request, controller.signal)).resolves.toMatchObject({
      ok: false, error: { code: 'aborted' },
    })
    expect(request).toHaveBeenCalledWith('/api/competencies', expect.objectContaining({ signal: controller.signal }))
  })

  it('reports a direct AbortError from the request as cancellation', async () => {
    const aborted = new DOMException('Aborted', 'AbortError')
    const request = vi.fn().mockRejectedValue(aborted)

    await expect(loadCompetencyCatalog(request)).resolves.toMatchObject({ ok: false, error: { code: 'aborted' } })
  })
})
