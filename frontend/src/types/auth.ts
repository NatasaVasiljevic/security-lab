import type { ReactNode } from 'react'
import type { ApiError, ApiResult } from '../api/http'
import type { AuthUser } from '../models/AuthUser'

export type AuthActionResult = { ok: true } | { ok: false; error: ApiError }

export type AuthProviderProps = {
  children: ReactNode
}

export type AuthContextValue = {
  user: AuthUser | null
  isLoading: boolean
  isAuthenticated: boolean
  sessionExpired: boolean
  initializationError: string | null
  refreshUser: () => Promise<ApiResult<AuthUser>>
  login: (email: string, password: string) => Promise<AuthActionResult>
  logout: () => Promise<AuthActionResult>
  request: (input: RequestInfo | URL, init?: RequestInit) => Promise<Response>
}
