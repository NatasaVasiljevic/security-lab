/**
 * LAB-06 - testovi studentskog spiska preduslova na detaljima laboratorije.
 * API pozivi su simulirani, bez potrebe za backendom.
 */

// @vitest-environment jsdom

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { cleanup, render, screen } from '@testing-library/react'

import StudentPrerequisites from '../components/prerequisites/StudentPrerequisites'
import { getLabTitle, getUnlockStatus } from '../api/prerequisites'

vi.mock('../api/prerequisites', () => ({
  getUnlockStatus: vi.fn(),
  getLabTitle: vi.fn(),
}))

const mockStatus = vi.mocked(getUnlockStatus)
const mockTitle = vi.mocked(getLabTitle)

describe('LAB-06 - studentski spisak preduslova', () => {
  beforeEach(() => {
    vi.resetAllMocks()
  })

  afterEach(() => {
    cleanup()
  })

  it('prikazuje preduslove koji nedostaju sa nazivima', async () => {
    mockStatus.mockResolvedValue({
      ok: true,
      data: { isUnlocked: false, missingPrerequisites: ['lab-2'] },
    })
    mockTitle.mockResolvedValue('Kontrola pristupa')

    render(<StudentPrerequisites laboratoryId="lab-1" />)

    expect(await screen.findByText('Kontrola pristupa')).toBeTruthy()
    expect(mockStatus).toHaveBeenCalledWith('lab-1')
    expect(mockTitle).toHaveBeenCalledWith('lab-2')
  })

  it('kada naziv nije dostupan, ne prikazuje GUID nego poruku', async () => {
    mockStatus.mockResolvedValue({
      ok: true,
      data: { isUnlocked: false, missingPrerequisites: ['lab-2'] },
    })
    mockTitle.mockResolvedValue(null)

    render(<StudentPrerequisites laboratoryId="lab-1" />)

    expect(
      await screen.findByText('Laboratorija (naziv nije dostupan)'),
    ).toBeTruthy()
    expect(screen.queryByText('lab-2')).toBeNull()
  })

  it('kada nema preduslova, prikazuje poruku umesto spiska', async () => {
    mockStatus.mockResolvedValue({
      ok: true,
      data: { isUnlocked: true, missingPrerequisites: [] },
    })

    render(<StudentPrerequisites laboratoryId="lab-1" />)

    expect(
      await screen.findByText('Nema preduslova koje treba prvo završiti.'),
    ).toBeTruthy()
    expect(screen.queryByRole('list')).toBeNull()
  })

  it('kada server odbije zahtev, prikazuje neutralnu poruku bez detalja servera', async () => {
    mockStatus.mockResolvedValue({
      ok: false,
      error: {
        status: 401,
        code: 'http_401',
        message: 'Niste prijavljeni.',
      },
    })

    render(<StudentPrerequisites laboratoryId="lab-1" />)

    expect(
      await screen.findByText('Preduslovi trenutno nisu dostupni.'),
    ).toBeTruthy()
    expect(screen.queryByText('Niste prijavljeni.')).toBeNull()
    expect(screen.queryByRole('alert')).toBeNull()
    expect(mockTitle).not.toHaveBeenCalled()
  })
})