// API za preduslove laboratorije (LAB-06).
// Ekran samo šalje zahteve i prikazuje odgovor servera.
// Server odlučuje o pravima, duplikatima i ciklusima.
// Zahtevi idu preko apiRequest, pa dobijaju CSRF zaglavlje i token sesije.

import { apiRequest, type ApiError, type ApiResult } from './http'
import { isUnlockStatus, type UnlockStatus } from './prerequisiteContracts'

export type { ApiError, ApiResult }
export type { UnlockStatus }

function invalidResponse<T>(): ApiResult<T> {
  return { ok: false, error: { status: 200, code: 'invalid_response', message: 'Server je vratio neočekivan odgovor.' } }
}

export type PrerequisiteResponse = {
  laboratoryId: string
  requiredLaboratoryId: string
}

const BASE = '/api/laboratories'

// Poruke za kodove koje vraća server (PrerequisitesController).
const MESSAGES: Record<string, string> = {
  forbidden: 'Nemate pravo da menjate preduslove ove laboratorije.',
  duplicate_prerequisite: 'Ova laboratorija je već preduslov.',
  prerequisite_cycle: 'Ovaj preduslov bi napravio ciklus u putu učenja.',
  invalid_prerequisite:
    'Preduslov nije ispravan. Laboratorija ne može biti sopstveni preduslov.',
  invalid_laboratory_id: 'ID laboratorije nije ispravan.',
  prerequisite_laboratory_not_found:
    'Laboratorija koju dodajete kao preduslov ne postoji.',
  prerequisite_storage_unavailable:
    'Čuvanje preduslova trenutno nije dostupno. Pokušajte kasnije.',
}

function withMessage<T>(result: ApiResult<T>): ApiResult<T> {
  if (result.ok) return result

  const known = MESSAGES[result.error.code]
  if (known) {
    return { ok: false, error: { ...result.error, message: known } }
  }
  // ASP.NET vraća 400 bez koda kada ID u telu zahteva nije ispravan GUID.
  if (result.error.status === 400 && result.error.code === 'http_400') {
    return {
      ok: false,
      error: { ...result.error, message: 'Uneti ID laboratorije nije ispravan.' },
    }
  }
  return result
}

// Server vraća listu ID-jeva direktnih preduslova.
export async function getPrerequisites(
  laboratoryId: string,
): Promise<ApiResult<string[]>> {
  const result = withMessage(
    await apiRequest<unknown>(
      'GET',
      `${BASE}/${encodeURIComponent(laboratoryId)}/prerequisites`,
    ),
  )
  if (!result.ok) return result
  if (!Array.isArray(result.data) || !result.data.every(id => typeof id === 'string' && id.trim().length > 0)) {
    return invalidResponse()
  }
  return { ok: true, data: result.data }
}

export async function addPrerequisite(
  laboratoryId: string,
  requiredLaboratoryId: string,
): Promise<ApiResult<PrerequisiteResponse>> {
  return withMessage(
    await apiRequest<PrerequisiteResponse>(
      'POST',
      `${BASE}/${encodeURIComponent(laboratoryId)}/prerequisites`,
      { requiredLaboratoryId },
    ),
  )
}

export async function removePrerequisite(
  laboratoryId: string,
  requiredLaboratoryId: string,
): Promise<ApiResult<void>> {
  return withMessage(
    await apiRequest<void>(
      'DELETE',
      `${BASE}/${encodeURIComponent(laboratoryId)}/prerequisites/${encodeURIComponent(requiredLaboratoryId)}`,
    ),
  )
}

// Server kaže da li je laboratorija otključana i koji preduslovi nedostaju.
export async function getUnlockStatus(
  laboratoryId: string,
): Promise<ApiResult<UnlockStatus>> {
  const result = withMessage(
    await apiRequest<unknown>(
      'GET',
      `${BASE}/${encodeURIComponent(laboratoryId)}/access`,
    ),
  )
  if (!result.ok) return result
  return isUnlockStatus(result.data) ? { ok: true, data: result.data } : invalidResponse()
}

// Naziv laboratorije iz kataloga; null ako nije dostupan studentu.
export async function getLabTitle(
  laboratoryId: string,
): Promise<string | null> {
  const result = await apiRequest<unknown>(
    'GET',
    `/api/catalog/${encodeURIComponent(laboratoryId)}`,
  )
  if (!result.ok || !result.data || typeof result.data !== 'object') return null
  const title = (result.data as Record<string, unknown>).title
  return typeof title === 'string' && title.trim().length > 0 ? title : null
}
