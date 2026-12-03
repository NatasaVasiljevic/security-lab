/**
 * LAB-06 - testovi API funkcija za studentski prikaz preduslova.
 * Server je simuliran preko setFetcher, bez pravog backenda.
 */

// @vitest-environment jsdom

import { afterEach, describe, expect, it } from 'vitest'
import { setFetcher } from '../api/http'
import { getLabTitle, getUnlockStatus } from '../api/prerequisites'

afterEach(() => {
  setFetcher((input, init) => fetch(input, init))
})

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

describe('getUnlockStatus', () => {
  it('poziva pravu adresu i vraća odluku servera', async () => {
    const calls: string[] = []
    setFetcher(async (input) => {
      calls.push(input)
      return json(200, { isUnlocked: false, missingPrerequisites: ['lab-2'] })
    })

    const result = await getUnlockStatus('lab-1')

    expect(calls).toContain('/api/laboratories/lab-1/access')
    expect(result.ok).toBe(true)
    if (!result.ok) return
    expect(result.data).toEqual({ isUnlocked: false, missingPrerequisites: ['lab-2'] })
  })

  it('neprijavljen korisnik dobija grešku, a ne otključano stanje', async () => {
    setFetcher(async () => json(401, {}))

    const result = await getUnlockStatus('lab-1')

    expect(result.ok).toBe(false)
    if (result.ok) return
    expect(result.error.status).toBe(401)
  })
})

describe('getLabTitle', () => {
  it('poziva katalog za tu laboratoriju i vraća naziv', async () => {
    const calls: string[] = []
    setFetcher(async (input) => {
      calls.push(input)
      return json(200, { title: 'Kontrola pristupa' })
    })

    const title = await getLabTitle('lab-2')

    expect(calls).toContain('/api/catalog/lab-2')
    expect(title).toBe('Kontrola pristupa')
  })

  it('vraća null kada katalog odgovori sa 404', async () => {
    setFetcher(async () => json(404, {}))

    expect(await getLabTitle('lab-2')).toBeNull()
  })

  it('vraća null kada odgovor nema naziv', async () => {
    setFetcher(async () => json(200, { nesto: 'drugo' }))

    expect(await getLabTitle('lab-2')).toBeNull()
  })
})