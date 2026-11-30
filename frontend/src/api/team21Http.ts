import { NetworkError } from '../models/ApiErrors'

/**
 * Transport and error mapping shared by the Team 21 frontend (ACC-01 courses, ACC-06 groups).
 * `send` is AuthContext.request in the app: the session cookie authenticates, csrfFetch adds the CSRF
 * token to state-changing requests, and a 401 signs the user out. The client never names the actor;
 * the server decides every right.
 */
export type Send = (input: RequestInfo | URL, init?: RequestInit) => Promise<Response>

export type Team21ErrorKind =
  | 'badRequest'
  | 'validation'
  | 'unauthorized'
  | 'forbidden'
  | 'notFound'
  | 'conflict'
  | 'network'
  | 'unknown'

/** A server text the UI knows. A reason is trusted only together with its expected status. */
export type KnownDetail = { message: string; reason?: string; status?: number }

export type ErrorCatalog = {
  details: ReadonlyMap<string, KnownDetail>
  fallback?: Partial<Record<Team21ErrorKind, string>>
}

export class Team21ApiError extends Error {
  constructor(
    public readonly kind: Team21ErrorKind,
    message: string,
    public readonly reason: string | null = null,
    public readonly status?: number,
  ) {
    super(message)
    this.name = 'Team21ApiError'
  }
}

const defaultMessages: Record<Team21ErrorKind, string> = {
  badRequest: 'Zahtev nije ispravan.',
  validation: 'Podaci nisu ispravni.',
  unauthorized: 'Sesija je istekla. Prijavi se ponovo.',
  forbidden: 'Nemaš dozvolu za ovu radnju.',
  notFound: 'Traženi podatak nije dostupan.',
  conflict: 'Izmena nije moguća u trenutnom stanju.',
  network: 'API nije dostupan. Pokušaj ponovo.',
  unknown: 'Zahtev nije uspeo. Pokušaj ponovo.',
}

function kindOf(status: number): Team21ErrorKind {
  switch (status) {
    case 400: return 'badRequest'
    case 401: return 'unauthorized'
    case 403: return 'forbidden'
    case 404: return 'notFound'
    case 409: return 'conflict'
    case 422: return 'validation'
    default: return 'unknown'
  }
}

async function errorFrom(response: Response, catalog: ErrorCatalog): Promise<Team21ApiError> {
  const kind = kindOf(response.status)
  const fallback = catalog.fallback?.[kind] ?? defaultMessages[kind]
  const problem: unknown = await response.json().catch(() => null)
  const detail = (problem as { detail?: unknown } | null)?.detail
  // A Map has no inherited keys, so "__proto__" or "toString" from a server never match
  const known = typeof detail === 'string' ? catalog.details.get(detail) : undefined

  // A known text under an unexpected status (e.g. a 500) is treated as unknown
  if (!known || (known.status !== undefined && known.status !== response.status)) {
    return new Team21ApiError(kind, fallback, null, response.status)
  }

  return new Team21ApiError(kind, known.message, known.reason ?? null, response.status)
}

/** Any failure as a Team21ApiError, so the UI only ever shows the safe messages above. */
export function toTeam21Error(error: unknown): Team21ApiError {
  if (error instanceof Team21ApiError) return error
  if (error instanceof NetworkError) return new Team21ApiError('network', defaultMessages.network)
  return new Team21ApiError('unknown', defaultMessages.unknown)
}

export async function call(send: Send, path: string, init: RequestInit, catalog: ErrorCatalog): Promise<Response> {
  const headers = new Headers(init.headers)
  if (init.body !== undefined) headers.set('Content-Type', 'application/json')

  let response: Response
  try {
    response = await send(path, { ...init, headers, cache: 'no-store' })
  } catch (error) {
    throw toTeam21Error(error)
  }

  if (!response.ok) throw await errorFrom(response, catalog)
  return response
}
