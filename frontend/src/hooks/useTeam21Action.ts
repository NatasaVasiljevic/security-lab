import { useCallback, useEffect, useRef, useState } from 'react'
import { unexpectedFailure } from '../api/team21Http'
import type { Team21Result } from '../api/team21Http'

/**
 * One Team 21 request at a time per panel (ACC-01 courses, ACC-06 groups and materials).
 * - The action resolves to a Team21Result; expected failures are values, not exceptions.
 * - A second start while one runs is ignored (a ref, so two clicks in the same tick count too).
 * - Unmounting (logout, other user, other course) aborts the request and drops its answer, so a late
 *   response can never write protected data into a screen it no longer belongs to.
 * Returns null for an ignored or dropped request.
 */
export function useTeam21Action() {
  const [busy, setBusy] = useState(false)
  const active = useRef<AbortController | null>(null)
  const mounted = useRef(false)

  useEffect(() => {
    mounted.current = true
    return () => {
      // Also runs between StrictMode's double mount; the aborted request must not block the next one
      mounted.current = false
      active.current?.abort()
      active.current = null
    }
  }, [])

  const run = useCallback(async <T>(
    action: (signal: AbortSignal) => Promise<Team21Result<T>>,
  ): Promise<Team21Result<T> | null> => {
    if (active.current) return null

    const current = new AbortController()
    active.current = current
    setBusy(true)
    const isCurrent = () => mounted.current && active.current === current

    let result: Team21Result<T>
    try {
      result = await action(current.signal)
    } catch {
      // Not an API answer: an unexpected defect in our code or a library. Shown as a generic failure,
      // never as success, and never with its message.
      result = unexpectedFailure()
    }

    if (!isCurrent()) return null
    active.current = null
    setBusy(false)
    return result
  }, [])

  return { busy, run }
}
