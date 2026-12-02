/**
 * Transport and error mapping shared by the Team 21 frontend (ACC-01 courses, ACC-06 groups).
 * `send` is AuthContext.request in the app: the session cookie authenticates, csrfFetch adds the CSRF
 * token to state-changing requests, and a 401 signs the user out. The client never names the actor;
 * the server decides every right.
 *
 * Result Pattern: every call resolves to a Team21Result, never throws for an expected failure (HTTP
 * error, unreachable API, cancelled request, unreadable or malformed body). The shape follows the shared
 * ApiResult<T> in ./http (`ok` / `data` / `error`; network failure has status 0).
 *
 * A JSON success body is data only after its validator accepts it (BL-M2-04). A body that does not match
 * the contract is an `invalidResponse` failure; after a state-changing request it is also `unconfirmed`,
 * because a 2xx said the change happened but the answer cannot confirm it.
 */
import type { Validator } from './team21Validation'

export type Send = (input: RequestInfo | URL, init?: RequestInit) => Promise<Response>

export type Team21ErrorKind =
  | 'badRequest'
  | 'validation'
  | 'unauthorized'
  | 'forbidden'
  | 'notFound'
  | 'conflict'
  | 'unavailable'
  | 'invalidResponse'
  | 'network'
  | 'unknown'

/** A failure as data. Only the fixed messages below are ever shown. */
export type Team21ApiError = {
  readonly kind: Team21ErrorKind
  readonly message: string
  readonly reason: string | null
  /** HTTP status; 0 when no response arrived (network, cancelled). */
  readonly status: number
}

export type Team21Result<T> =
  | { readonly ok: true; readonly data: T }
  | { readonly ok: false; readonly error: Team21ApiError }

/** A server text the UI knows. A reason is trusted only together with its expected status. */
export type KnownDetail = { message: string; reason?: string; status?: number }

export type ErrorCatalog = {
  details: ReadonlyMap<string, KnownDetail>
  fallback?: Partial<Record<Team21ErrorKind, string>>
}

const defaultMessages: Record<Team21ErrorKind, string> = {
  badRequest: 'Zahtev nije ispravan.',
  validation: 'Podaci nisu ispravni.',
  unauthorized: 'Sesija je istekla. Prijavi se ponovo.',
  forbidden: 'Nemaš dozvolu za ovu radnju.',
  notFound: 'Traženi podatak nije dostupan.',
  conflict: 'Izmena nije moguća u trenutnom stanju.',
  unavailable: 'Servis je privremeno nedostupan. Pokušaj ponovo kasnije.',
  invalidResponse: 'API je vratio neispravne podatke.',
  network: 'API nije dostupan. Pokušaj ponovo.',
  unknown: 'Zahtev nije uspeo. Pokušaj ponovo.',
}

export const ok = <T>(data: T): Team21Result<T> => ({ ok: true, data })

export const failure = <T = never>(
  kind: Team21ErrorKind, message = defaultMessages[kind], reason: string | null = null, status = 0,
): Team21Result<T> => ({ ok: false, error: { kind, message, reason, status } })

/** For an unexpected error (a defect, not an API answer): a safe, generic failure. */
export function unexpectedFailure<T = never>(): Team21Result<T> {
  return failure('unknown')
}

function kindOf(status: number): Team21ErrorKind {
  switch (status) {
    case 400: return 'badRequest'
    case 401: return 'unauthorized'
    case 403: return 'forbidden'
    case 404: return 'notFound'
    case 409: return 'conflict'
    case 422: return 'validation'
    case 503: return 'unavailable'
    default: return 'unknown'
  }
}

async function readJson(response: Response): Promise<Team21Result<unknown>> {
  try {
    return ok(await response.json())
  } catch {
    // Library error while parsing the body: reported as a failure, never thrown on
    return failure('unknown', undefined, null, response.status)
  }
}

async function errorFrom<T>(response: Response, catalog: ErrorCatalog): Promise<Team21Result<T>> {
  const kind = kindOf(response.status)
  const fallback = catalog.fallback?.[kind] ?? defaultMessages[kind]
  const body = await readJson(response)
  const detail = body.ok ? (body.data as { detail?: unknown } | null)?.detail : undefined
  // A Map has no inherited keys, so "__proto__" or "toString" from a server never match
  const known = typeof detail === 'string' ? catalog.details.get(detail) : undefined

  // A known text under an unexpected status (e.g. a 500) is treated as unknown
  if (!known || (known.status !== undefined && known.status !== response.status)) {
    return failure(kind, fallback, null, response.status)
  }

  return failure(kind, known.message, known.reason ?? null, response.status)
}

/**
 * Sends one request. A rejection of `send` means no response arrived: fetch failed, the request was
 * aborted, or the shared transport reported it (NetworkError today). It is caught here, where it
 * enters our code, and becomes a `network` failure.
 */
async function send(sendFn: Send, path: string, init: RequestInit, catalog: ErrorCatalog): Promise<Team21Result<Response>> {
  const headers = new Headers(init.headers)
  if (init.body !== undefined) headers.set('Content-Type', 'application/json')

  let response: Response
  try {
    response = await sendFn(path, { ...init, headers, cache: 'no-store' })
  } catch {
    return failure('network')
  }

  return response.ok ? ok(response) : errorFrom(response, catalog)
}

/** A request whose successful answer has no body we need (204, or a body we ignore). */
export async function callNoContent(sendFn: Send, path: string, init: RequestInit, catalog: ErrorCatalog): Promise<Team21Result<void>> {
  const result = await send(sendFn, path, init, catalog)
  return result.ok ? ok(undefined) : result
}

/** Shown when a 2xx answer to a change cannot be read: the change may or may not have happened. */
export const UNCONFIRMED_CHANGE_MESSAGE =
  'Server nije potvrdio izmenu. Osveži prikaz i proveri trenutno stanje pre nego što pokušaš ponovo.'

/**
 * A 2xx answer whose body is not valid JSON or does not match the contract. Never shown, never used.
 * After a state-changing request the outcome is unknown, so it is reported as unconfirmed, not failed.
 */
function invalidResponse<T>(init: RequestInit, status: number): Team21Result<T> {
  const changing = (init.method ?? 'GET').toUpperCase() !== 'GET'
  return changing
    ? failure('invalidResponse', UNCONFIRMED_CHANGE_MESSAGE, 'unconfirmed', status)
    : failure('invalidResponse', undefined, null, status)
}

/**
 * A request whose successful answer is JSON of type T. The body is data only if `isValid` accepts it;
 * an unreadable or malformed body is a failure with the real status, and nothing of it is shown.
 */
export async function callJson<T>(
  sendFn: Send, path: string, init: RequestInit, catalog: ErrorCatalog, isValid: Validator<T>,
): Promise<Team21Result<T>> {
  const result = await send(sendFn, path, init, catalog)
  if (!result.ok) return result

  const body = await readJson(result.data)
  if (!body.ok) return invalidResponse(init, result.data.status)

  const data = body.data
  return isValid(data) ? ok(data) : invalidResponse(init, result.data.status)
}
