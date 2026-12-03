import type { UnauthorizedHandler } from '../types/api'
import { csrfFetch } from './csrf'

export async function apiFetch(
  input: RequestInfo | URL,
  init: RequestInit = {},
  onUnauthorized?: UnauthorizedHandler
): Promise<Response> {
  // US-15: csrfFetch adds the CSRF header to state-changing requests.
  const response = await csrfFetch(input, {
    ...init,
    credentials: 'same-origin'
  })

  if (response.status === 401) {
    onUnauthorized?.()
  }

  return response
}
