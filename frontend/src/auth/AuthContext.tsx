import { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react'
import { apiFetch } from './apiClient'
import type { ApiError, ApiResult } from '../api/http'
import type { AuthUser } from '../models/AuthUser'
import { getCurrentUser, login as loginRequest, logout as logoutRequest } from './authApi'
import { readCsrfCookie, refreshCsrfToken } from './csrf'
import type { AuthActionResult, AuthContextValue, AuthProviderProps } from '../types/auth'

const unavailableError: ApiError = {
  status: 0,
  code: 'auth_context_unavailable',
  message: 'Authentication is unavailable outside the application provider.'
}

const unauthenticatedContext: AuthContextValue = {
  user: null,
  isLoading: false,
  isAuthenticated: false,
  sessionExpired: false,
  initializationError: null,
  refreshUser: async () => ({ ok: false, error: unavailableError }),
  login: async () => ({ ok: false, error: unavailableError }),
  logout: async () => ({ ok: false, error: unavailableError }),
  request: async () => new Response(null, { status: 401 })
}

const AuthContext = createContext<AuthContextValue>(unauthenticatedContext)

type SessionState = { user: AuthUser | null; sessionExpired: boolean }
const signedOutSession: SessionState = { user: null, sessionExpired: false }

function sessionErrorMessage(error: ApiError): string {
  if (error.status === 0) {
    return 'Session check failed because the API is unavailable.'
  }
  if (error.status >= 500) {
    return 'Session check failed because the authentication service is unavailable.'
  }
  return 'Session check failed. Please try again.'
}

export function AuthProvider({ children }: AuthProviderProps) {
  const [{ user, sessionExpired }, setSession] = useState(signedOutSession)
  const [isLoading, setIsLoading] = useState(true)
  const [initializationError, setInitializationError] = useState<string | null>(null)

  useEffect(() => {
    let active = true
    // US-15: get the CSRF cookies before the first form is sent, so login does not start with a 403 and a retry.
    if (!readCsrfCookie()) void refreshCsrfToken()
    void getCurrentUser()
      .then(result => {
        if (active) {
          if (result.ok) {
            setSession({ user: result.data, sessionExpired: false })
            setInitializationError(null)
          } else {
            setSession(signedOutSession)
            setInitializationError(sessionErrorMessage(result.error))
          }
        }
      })
      .finally(() => {
        if (active) setIsLoading(false)
      })

    return () => { active = false }
  }, [])

  const handleUnauthorized = useCallback(() => {
    setSession(current => current.user ? { user: null, sessionExpired: true } : current)
  }, [])

  const refreshUser = useCallback(async (): Promise<ApiResult<AuthUser>> => {
    const result = await getCurrentUser()
    if (!result.ok) return result
    if (!result.data) {
      return {
        ok: false,
        error: {
          status: 401,
          code: 'session_not_active',
          message: 'Login did not create an active session.'
        }
      }
    }
    setSession({ user: result.data, sessionExpired: false })
    setInitializationError(null)
    return { ok: true, data: result.data }
  }, [])

  const login = useCallback(async (email: string, password: string): Promise<AuthActionResult> => {
    const result = await loginRequest(email, password)
    if (!result.ok) return result
    const refreshed = await refreshUser()
    return refreshed.ok ? { ok: true } : refreshed
  }, [refreshUser])

  const logout = useCallback(async (): Promise<AuthActionResult> => {
    const result = await logoutRequest()
    if (!result.ok) return result
    setSession(signedOutSession)
    // US-15: logout removes the CSRF cookies of the ended session; get a new pair for the next login.
    void refreshCsrfToken()
    return { ok: true }
  }, [])

  const request = useCallback(
    (input: RequestInfo | URL, init?: RequestInit) => apiFetch(input, init, handleUnauthorized),
    [handleUnauthorized]
  )

  const value = useMemo<AuthContextValue>(() => ({
    user,
    isLoading,
    isAuthenticated: user !== null,
    sessionExpired,
    initializationError,
    refreshUser,
    login,
    logout,
    request
  }), [user, isLoading, sessionExpired, initializationError, refreshUser, login, logout, request])

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>
}

export function useAuth(): AuthContextValue {
  return useContext(AuthContext)
}
