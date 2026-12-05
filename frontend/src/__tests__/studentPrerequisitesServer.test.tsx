/**
 * LAB-06 - studentski spisak preduslova sa pravim API slojem.
 * Simuliran je samo server (setFetcher), ne i api/prerequisites.
 */

// @vitest-environment jsdom

import { afterEach, describe, expect, it } from 'vitest'
import { cleanup, render, screen } from '@testing-library/react'
import { setFetcher } from '../api/http'
import StudentPrerequisites from '../components/prerequisites/StudentPrerequisites'
import PrerequisitesEditor from '../components/prerequisites/PrerequisitesEditor'

afterEach(() => {
  cleanup()
  setFetcher((input, init) => fetch(input, init))
})

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  })
}

describe('LAB-06 - studentski spisak preduslova sa simuliranim serverom', () => {
  it('nastavnički ekran za neispravnu listu prikazuje grešku umesto pada prikaza', async () => {
    setFetcher(async () => json(200, { prerequisites: ['lab-a'] }))
    render(<PrerequisitesEditor laboratoryId="lab-1" />)
    expect((await screen.findByRole('alert')).textContent).toBe('Server je vratio neočekivan odgovor.')
    expect(screen.queryByText('Laboratorija nema definisane preduslove.')).toBeNull()
    expect(screen.queryByText('lab-a')).toBeNull()
  })
  it.each([
    { isUnlocked: false, missingPrerequisites: [] },
    { isUnlocked: true, missingPrerequisites: ['lab-a'] },
  ])('kontradiktoran odgovor prikazuje neutralnu poruku: %j', async payload => {
    setFetcher(async () => json(200, payload))
    render(<StudentPrerequisites laboratoryId="lab-1" />)
    expect(await screen.findByText('Preduslovi trenutno nisu dostupni.')).toBeTruthy()
    expect(screen.queryByText('Nema preduslova koje treba prvo završiti.')).toBeNull()
  })
  it('odgovor bez očekivanih polja prikazuje neutralnu poruku', async () => {
    setFetcher(async () => json(200, { nesto: 'drugo' }))

    render(<StudentPrerequisites laboratoryId="lab-1" />)

    expect(await screen.findByText('Preduslovi trenutno nisu dostupni.')).toBeTruthy()
  })

  it('stavka koja nije tekst se odbija i prikazuje neutralnu poruku', async () => {
    setFetcher(async () => json(200, { isUnlocked: false, missingPrerequisites: ['lab-a', 42] }))

    render(<StudentPrerequisites laboratoryId="lab-1" />)

    expect(await screen.findByText('Preduslovi trenutno nisu dostupni.')).toBeTruthy()
  })

  it('naziv dolazi iz kataloga, a nevidljiva laboratorija ne otkriva ID', async () => {
    setFetcher(async (input) => {
      if (input === '/api/laboratories/lab-1/access') {
        return json(200, { isUnlocked: false, missingPrerequisites: ['lab-a', 'lab-skrivena'] })
      }
      if (input === '/api/catalog/lab-a') {
        return json(200, { title: 'Prva' })
      }
      return json(404, {})
    })

    render(<StudentPrerequisites laboratoryId="lab-1" />)

    expect(await screen.findByText('Prva')).toBeTruthy()
    expect(screen.getByText('Laboratorija (naziv nije dostupan)')).toBeTruthy()
    expect(screen.queryByText('lab-skrivena')).toBeNull()
  })
})
