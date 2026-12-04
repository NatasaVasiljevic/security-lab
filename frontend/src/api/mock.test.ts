import { afterEach, describe, expect, it, vi } from 'vitest'
import { mockFetcher } from './mock'

afterEach(() => {
  vi.unstubAllGlobals()
})

describe('mock authentication passthrough', () => {
  it.each([
    ['GET', '/api/auth/me'],
    ['POST', '/api/auth/logout']
  ])('forwards %s %s to the real backend', async (method, path) => {
    const response = new Response(null, { status: 204 })
    const realFetch = vi.fn(async () => response)
    vi.stubGlobal('fetch', realFetch)

    await expect(mockFetcher(path, { method })).resolves.toBe(response)
    expect(realFetch).toHaveBeenCalledWith(path, { method })
  })
})
