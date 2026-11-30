import { afterEach, describe, expect, it, vi } from 'vitest'
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import TranslationForm from './TranslationForm'

const LAB = '7d3f1c2a-5b8e-4c1d-9a6f-2e4b8c0d1a11'
const REVISION = 'b2c4e6a8-1d3f-4a5b-8c7d-9e0f1a2b3c01'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

function respond(status: number, body?: unknown) {
  const fetchMock = vi.fn().mockResolvedValue(new Response(body === undefined ? null : JSON.stringify(body), { status }))
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}

function fill(values: { lab?: string; revision?: string; title?: string; description?: string }) {
  fireEvent.change(screen.getByLabelText('ID laboratorije'), { target: { value: values.lab ?? LAB } })
  fireEvent.change(screen.getByLabelText('ID revizije (nacrt)'), { target: { value: values.revision ?? REVISION } })
  fireEvent.change(screen.getByLabelText('Naslov (engleski)'), { target: { value: values.title ?? 'Secure configuration' } })
  fireEvent.change(screen.getByLabelText('Opis (engleski)'), { target: { value: values.description ?? 'Description' } })
}

function submit() {
  fireEvent.submit(screen.getByRole('button', { name: 'Dodaj prevod' }))
}

describe('LAB-07 forma za engleski prevod', () => {
  it('nastavnik autor: 201 i poruka da je prevod dodat nacrtu', async () => {
    const fetchMock = respond(201, { revisionId: REVISION, language: 'en' })
    render(<TranslationForm />)

    fill({})
    submit()

    const status = await screen.findByRole('status')
    expect(status.textContent).toContain('HTTP 201')
    expect(status.textContent).toContain('dodat nacrtu revizije')
    expect(JSON.parse(fetchMock.mock.calls[0][1].body).language).toBe('en')
  })

  it('student: 403 sa servera, ništa se ne dodaje', async () => {
    respond(403, { code: 'FORBIDDEN' })
    render(<TranslationForm />)

    fill({})
    submit()

    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toContain('Nemate dozvolu')
    expect(alert.textContent).toContain('HTTP 403')
  })

  it('objavljena revizija: 409 sa jasnom porukom', async () => {
    respond(409, { code: 'REVISION_NOT_DRAFT' })
    render(<TranslationForm />)

    fill({})
    submit()

    expect((await screen.findByRole('alert')).textContent).toContain('samo nacrtu revizije')
  })

  it('bez prijave: 401 i link na prijavu', async () => {
    respond(401, { title: 'Unauthenticated' })
    render(<TranslationForm />)

    fill({})
    submit()

    expect((await screen.findByRole('alert')).textContent).toContain('Niste prijavljeni')
    expect(screen.getByRole('link', { name: 'Prijavite se' }).getAttribute('href')).toBe('/login')
  })

  it('400: poruka je naša, a polje naslova je označeno', async () => {
    respond(400, { code: 'INVALID_TITLE', message: 'Title must not be empty.' })
    render(<TranslationForm />)

    fill({ title: 'x' })
    submit()

    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toContain('najviše 200 znakova')
    expect(alert.textContent).not.toContain('Title must not be empty')
    expect(screen.getByLabelText('Naslov (engleski)').getAttribute('aria-invalid')).toBe('true')
  })

  it('bez ID-ja revizije ili naslova ništa se ne šalje', () => {
    const fetchMock = vi.fn()
    vi.stubGlobal('fetch', fetchMock)
    render(<TranslationForm />)

    fill({ revision: '' })
    submit()
    expect(screen.getByLabelText('ID revizije (nacrt)').getAttribute('aria-invalid')).toBe('true')

    fill({ title: '  ' })
    submit()
    expect(screen.getByLabelText('Naslov (engleski)').getAttribute('aria-invalid')).toBe('true')

    expect(fetchMock).not.toHaveBeenCalled()
  })

  it('pristupačnost: engleska polja imaju lang="en", sva polja imaju ime, dugme je submit', () => {
    const { container } = render(<TranslationForm />)
    for (const name of ['Naslov (engleski)', 'Opis (engleski)', 'Uputstvo (engleski)']) {
      expect(screen.getByRole('textbox', { name }).getAttribute('lang')).toBe('en')
    }
    expect(screen.getByRole('textbox', { name: 'ID laboratorije' })).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Dodaj prevod' }).getAttribute('type')).toBe('submit')
    expect(container.querySelector('[tabindex]:not([tabindex="0"]):not([tabindex="-1"])')).toBeNull()
  })
})
