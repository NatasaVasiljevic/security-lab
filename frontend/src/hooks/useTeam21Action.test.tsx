import { act, renderHook } from '@testing-library/react'
import { afterEach, expect, it } from 'vitest'
import { cleanup } from '@testing-library/react'
import { ok } from '../api/team21Http'
import type { Team21Result } from '../api/team21Http'
import { useTeam21Action } from './useTeam21Action'

// Request lifecycle with the Result Pattern: the hook passes results through, turns an unexpected
// defect into a generic failure, ignores a second start and drops answers after unmount.

afterEach(() => cleanup())

function deferred<T>() {
  let resolve!: (value: Team21Result<T>) => void
  const promise = new Promise<Team21Result<T>>(done => { resolve = done })
  return { promise, resolve }
}

it('passes a typed result through unchanged', async () => {
  const { result } = renderHook(() => useTeam21Action())
  const failure: Team21Result<number> = {
    ok: false, error: { kind: 'conflict', message: 'Poruka.', reason: 'x', status: 409 },
  }

  let success: Team21Result<number> | null = null
  let failed: Team21Result<number> | null = null
  await act(async () => { success = await result.current.run(async () => ok(7)) })
  await act(async () => { failed = await result.current.run(async () => failure) })

  expect(success).toEqual({ ok: true, data: 7 })
  expect(failed).toBe(failure)
  expect(result.current.busy).toBe(false)
})

it('turns an unexpected exception into a generic failure without its message', async () => {
  const { result } = renderHook(() => useTeam21Action())

  let outcome: Team21Result<number> | null = null
  await act(async () => {
    outcome = await result.current.run<number>(async () => { throw new Error('Host=db;Password=secret') })
  })

  expect(outcome).toEqual({
    ok: false,
    error: { kind: 'unknown', message: 'Zahtev nije uspeo. Pokušaj ponovo.', reason: null, status: 0 },
  })
  expect(result.current.busy).toBe(false)
})

it('ignores a second start while one request runs', async () => {
  const { result } = renderHook(() => useTeam21Action())
  const pending = deferred<number>()
  let first: Promise<Team21Result<number> | null> = Promise.resolve(null)
  let second: Team21Result<number> | null = ok(0)

  await act(async () => {
    first = result.current.run(() => pending.promise)
    second = await result.current.run(async () => ok(2))
  })
  await act(async () => pending.resolve(ok(1)))

  expect(second).toBeNull()
  expect(await first).toEqual({ ok: true, data: 1 })
})

it('aborts on unmount and drops the late answer', async () => {
  const { result, unmount } = renderHook(() => useTeam21Action())
  const pending = deferred<number>()
  let signal: AbortSignal | undefined
  let outcome: Promise<Team21Result<number> | null> = Promise.resolve(null)

  act(() => {
    outcome = result.current.run(s => { signal = s; return pending.promise })
  })
  unmount()
  pending.resolve(ok(1))

  expect(signal?.aborted).toBe(true)
  expect(await outcome).toBeNull()
})
