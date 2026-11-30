import { useCallback, useEffect, useRef, useState } from 'react'
import { Acc06Error, toAcc06Error } from '../../api/acc06'

export type ActionOutcome<T> =
  | { ok: true; value: T }
  | { ok: false; error: Acc06Error }

/**
 * One ACC-06 request at a time per panel.
 * - A second start while one runs is ignored (a ref, so two clicks in the same tick count too).
 * - Unmounting (logout, other user, other course) aborts the request and drops its answer, so a late
 *   response can never write protected data into a screen it no longer belongs to.
 * Returns null for an ignored or dropped request.
 */
export function useAcc06Action() {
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
    action: (signal: AbortSignal) => Promise<T>,
  ): Promise<ActionOutcome<T> | null> => {
    if (active.current) return null

    const current = new AbortController()
    active.current = current
    setBusy(true)
    const isCurrent = () => mounted.current && active.current === current

    try {
      const value = await action(current.signal)
      return isCurrent() ? { ok: true, value } : null
    } catch (error) {
      return isCurrent() ? { ok: false, error: toAcc06Error(error) } : null
    } finally {
      if (isCurrent()) {
        active.current = null
        setBusy(false)
      }
    }
  }, [])

  return { busy, run }
}
