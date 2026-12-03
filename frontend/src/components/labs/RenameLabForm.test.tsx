import { afterEach, describe, expect, it, vi } from 'vitest'
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import RenameLabForm from './RenameLabForm'

const teacher = { id: '11111111-1111-1111-1111-111111111111', role: 'Teacher' } as const
const student = { id: '22222222-2222-2222-2222-222222222222', role: 'Student' } as const
const LAB = '7d3f1c2a-5b8e-4c1d-9a6f-2e4b8c0d1a11'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

function respond(status: number, body?: unknown) {
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(body === undefined ? null : JSON.stringify(body), { status })))
}

function submit(labId: string, title: string) {
  fireEvent.change(screen.getByLabelText('ID laboratorije'), { target: { value: labId } })
  fireEvent.change(screen.getByLabelText('Novi naslov'), { target: { value: title } })
  // submit forme je isto što i Enter u polju ili klik na dugme
  fireEvent.submit(screen.getByRole('button', { name: 'Promeni naslov' }))
}

describe('LAB-01 promena naslova', () => {
  it('uspeh: novi naslov se prikazuje kao tekst, a ID ostaje isti', async () => {
    respond(200, { id: LAB, title: '<b>Novi</b> naslov', status: 'Draft' })
    const { container } = render(<RenameLabForm user={teacher} />)

    submit(LAB, '<b>Novi</b> naslov')

    const status = await screen.findByRole('status')
    expect(status.textContent).toContain('HTTP 200')
    expect(status.textContent).toContain('<b>Novi</b> naslov')
    expect(status.textContent).toContain(LAB)
    expect(container.querySelector('.labs-result b')).toBeNull()
  })

  it('student: 403 sa servera', async () => {
    respond(403, { title: 'Access denied' })
    render(<RenameLabForm user={student} />)

    submit(LAB, 'Naslov')

    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toContain('Nemate dozvolu')
    expect(alert.textContent).toContain('HTTP 403')
  })

  it('tuđa ili nepostojeća laboratorija: ista poruka 404', async () => {
    respond(404, { code: 'NOT_FOUND' })
    render(<RenameLabForm user={teacher} />)

    submit(LAB, 'Naslov')

    expect((await screen.findByRole('alert')).textContent).toContain('Laboratorija ne postoji ili nemate pristup')
  })

  it('400 INVALID_TITLE: poruka je vezana za polje naslova', async () => {
    respond(400, { code: 'INVALID_TITLE' })
    render(<RenameLabForm user={teacher} />)

    submit(LAB, 'x')

    expect((await screen.findByRole('alert')).textContent).toContain('najviše 200 znakova')
    expect(screen.getByLabelText('Novi naslov').getAttribute('aria-invalid')).toBe('true')
  })

  it('bez prijave: 401 i link na prijavu', async () => {
    respond(401, { title: 'Unauthenticated' })
    render(<RenameLabForm user={null} />)

    submit(LAB, 'Naslov')

    expect((await screen.findByRole('alert')).textContent).toContain('Niste prijavljeni')
    expect(screen.getByRole('link', { name: 'Prijavite se' }).getAttribute('href')).toBe('/login')
  })

  it('prazna polja se ne šalju serveru', () => {
    const fetchMock = vi.fn()
    vi.stubGlobal('fetch', fetchMock)
    render(<RenameLabForm user={teacher} />)

    submit('', 'Naslov')
    expect(screen.getByLabelText('ID laboratorije').getAttribute('aria-invalid')).toBe('true')
    submit(LAB, '   ')
    expect(screen.getByLabelText('Novi naslov').getAttribute('aria-invalid')).toBe('true')

    expect(fetchMock).not.toHaveBeenCalled()
  })

  it('tastatura i čitač ekrana: polja imaju ime, dugme je submit, nema pomerenog redosleda Tab-a', () => {
    const { container } = render(<RenameLabForm user={teacher} />)
    expect(screen.getByRole('textbox', { name: 'ID laboratorije' })).toBeTruthy()
    expect(screen.getByRole('textbox', { name: 'Novi naslov' }).getAttribute('aria-describedby')).toBe('labs-rename-title-hint')
    expect(screen.getByRole('button', { name: 'Promeni naslov' }).getAttribute('type')).toBe('submit')
    expect(container.querySelector('[tabindex]:not([tabindex="0"]):not([tabindex="-1"])')).toBeNull()
  })
})
