import type { AuthContextValue } from '../types/auth'
import type { ApiResult } from './http'

export type Competency = {
  id: string
  name: string
  description: string | null
}

export type LaboratoryCompetencies = {
  laboratoryId: string
  laboratoryTitle: string
  canManage: boolean
  competencies: Competency[]
}

type CompetencyRequest = AuthContextValue['request']

const invalidResponseMessage = 'Server je vratio neočekivan odgovor za kompetencije.'

function failure(status: number, code: string, message: string): ApiResult<never> {
  return { ok: false, error: { status, code, message } }
}

const abortedRequest = failure(0, 'aborted', 'Kompetencije nisu učitane. Pokušajte ponovo.')

function invalidResponse(response: Response): ApiResult<never> {
  return failure(response.status, 'invalid_response', invalidResponseMessage)
}

function errorMessage(status: number): string {
  switch (status) {
    case 400: return 'Proverite laboratoriju i izabranu kompetenciju.'
    case 401: return 'Sesija je istekla. Prijavite se ponovo.'
    case 403:
    case 404: return 'Laboratorija nije dostupna ili nemate pravo pristupa.'
    case 503: return 'Kompetencije trenutno nisu dostupne. Pokušajte ponovo.'
    default: return 'Zahtev za kompetencije nije uspeo. Pokušajte ponovo.'
  }
}

function isAbort(error: unknown, signal?: AbortSignal): boolean {
  return signal?.aborted === true || (isRecord(error) && error.name === 'AbortError')
}

async function send(
  request: CompetencyRequest,
  path: string,
  method: 'GET' | 'PUT' | 'DELETE',
  signal?: AbortSignal,
): Promise<ApiResult<Response>> {
  if (signal?.aborted) return abortedRequest
  let response: Response
  try {
    response = await request(path, { method, cache: 'no-store', signal })
  } catch (error) {
    return isAbort(error, signal)
      ? abortedRequest
      : failure(0, 'network_error', 'Server nije dostupan. Proverite vezu i pokušajte ponovo.')
  }
  if (signal?.aborted) return abortedRequest
  if (response.ok) return { ok: true, data: response }
  if (response.status === 404 && method !== 'GET') {
    const body = await readJson(response, signal)
    if (!body.ok && body.error.code === 'aborted') return body
    if (body.ok && isRecord(body.data) && body.data.error === 'competency_not_found') {
      return failure(404, 'competency_not_found', 'Izabrana kompetencija više nije dostupna. Učitajte prikaz ponovo.')
    }
  }
  return failure(response.status, 'http_error', errorMessage(response.status))
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value)
}

function isCompetency(value: unknown): value is Competency {
  return isRecord(value)
    && typeof value.id === 'string' && value.id.trim() !== ''
    && typeof value.name === 'string' && value.name.trim() !== ''
    && (value.description === null || typeof value.description === 'string')
}

function isCompetencyList(value: unknown): value is Competency[] {
  return Array.isArray(value) && value.every(isCompetency)
}

async function readJson(response: Response, signal?: AbortSignal): Promise<ApiResult<unknown>> {
  if (signal?.aborted) return abortedRequest
  try {
    const body: unknown = await response.json()
    return signal?.aborted ? abortedRequest : { ok: true, data: body }
  } catch (error) {
    return isAbort(error, signal) ? abortedRequest : invalidResponse(response)
  }
}

function laboratoryPath(laboratoryId: string): string {
  return `/api/laboratories/${encodeURIComponent(laboratoryId)}/competencies`
}

export async function loadLaboratoryCompetencies(
  request: CompetencyRequest,
  laboratoryId: string,
  signal?: AbortSignal,
): Promise<ApiResult<LaboratoryCompetencies>> {
  const sent = await send(request, laboratoryPath(laboratoryId), 'GET', signal)
  if (!sent.ok) return sent
  const result = await readJson(sent.data, signal)
  if (!result.ok) return result
  const body = result.data
  if (!isRecord(body)
    || typeof body.laboratoryId !== 'string'
    || body.laboratoryId.toLowerCase() !== laboratoryId.toLowerCase()
    || typeof body.laboratoryTitle !== 'string' || body.laboratoryTitle.trim() === ''
    || typeof body.canManage !== 'boolean'
    || !isCompetencyList(body.competencies)) {
    return invalidResponse(sent.data)
  }
  return {
    ok: true,
    data: {
      laboratoryId: body.laboratoryId,
      laboratoryTitle: body.laboratoryTitle,
      canManage: body.canManage,
      competencies: body.competencies,
    },
  }
}

export async function loadCompetencyCatalog(
  request: CompetencyRequest,
  signal?: AbortSignal,
): Promise<ApiResult<Competency[]>> {
  const sent = await send(request, '/api/competencies', 'GET', signal)
  if (!sent.ok) return sent
  const result = await readJson(sent.data, signal)
  if (!result.ok) return result
  const body = result.data
  if (!isRecord(body) || !isCompetencyList(body.competencies)) {
    return invalidResponse(sent.data)
  }
  return { ok: true, data: body.competencies }
}

export async function addLaboratoryCompetency(
  request: CompetencyRequest,
  laboratoryId: string,
  competencyId: string,
  signal?: AbortSignal,
): Promise<ApiResult<void>> {
  const path = `${laboratoryPath(laboratoryId)}/${encodeURIComponent(competencyId)}`
  const sent = await send(request, path, 'PUT', signal)
  if (!sent.ok) return sent
  if (sent.data.status !== 201 && sent.data.status !== 204) {
    return invalidResponse(sent.data)
  }
  return { ok: true, data: undefined }
}

export async function removeLaboratoryCompetency(
  request: CompetencyRequest,
  laboratoryId: string,
  competencyId: string,
  signal?: AbortSignal,
): Promise<ApiResult<void>> {
  const path = `${laboratoryPath(laboratoryId)}/${encodeURIComponent(competencyId)}`
  const sent = await send(request, path, 'DELETE', signal)
  if (!sent.ok) return sent
  return sent.data.status === 204 ? { ok: true, data: undefined } : invalidResponse(sent.data)
}
