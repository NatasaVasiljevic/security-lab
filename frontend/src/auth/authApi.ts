import { apiRequest, type ApiResult } from '../api/http'
import type { AuthUser } from '../models/AuthUser'
import type { AuthActionResult } from '../types/auth'

export async function getCurrentUser(): Promise<ApiResult<AuthUser | null>> {
  const result = await apiRequest<AuthUser>('GET', '/api/auth/me')
  if (!result.ok && result.error.status === 401) return { ok: true, data: null }
  return result
}

export async function login(email: string, password: string): Promise<AuthActionResult> {
  const result = await apiRequest<never>('POST', '/api/auth/login', { email, password })
  return result.ok ? { ok: true } : result
}

export async function logout(): Promise<AuthActionResult> {
  const result = await apiRequest<never>('POST', '/api/auth/logout')
  return result.ok ? { ok: true } : result
}
