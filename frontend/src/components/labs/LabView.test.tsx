import { afterEach, describe, expect, it, vi } from 'vitest'
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import LabView from './LabView'
import { DEMO_LAB_ID, DEMO_XSS_LAB_ID, fakeLabContentResponse, XSS_TITLE } from '../../api/fakeLabContent'
import { TEST_USER_HEADER } from '../../api/labs'
import type { TestUser } from '../../api/labs'

const student = { id: 'ana', role: 'Student' } as const

/**
 * Glumi LAB-07 server: odgovara na GET /api/laboratories/{id}/content?lang= podacima iz fakeLabContent.
 * `session` predstavlja kolačić prave sesije (null = nije prijavljen). Beleži poslata zaglavlja.
 */
function stubServer(session: TestUser) {
  const sentHeaders: Record<string, string>[] = []
  vi.stubGlobal('fetch', vi.fn(async (url: string, init?: RequestInit) => {
    sentHeaders.push((init?.headers ?? {}) as Record<string, string>)
    const match = /^\/api\/laboratories\/([^/]+)\/content\?lang=(.*)$/.exec(url)
    if (!match) return new Response(null, { status: 404 })
    return fakeLabContentResponse(decodeURIComponent(match[1]), decodeURIComponent(match[2]), session)
  }))
  return sentHeaders
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

function openLab(id: string) {
  fireEvent.change(screen.getByLabelText('ID laboratorije'), { target: { value: id } })
  fireEvent.click(screen.getByRole('button', { name: 'Prikaži laboratoriju' }))
}

describe('LAB-07 prikaz laboratorije (pravi endpoint)', () => {
  it('SEC-05: naslov <script>alert(1)</script> prikazuje se kao običan tekst i ne izvršava se', async () => {
    stubServer(student)
    const { container } = render(<LabView user={null} />)
    openLab(DEMO_XSS_LAB_ID)

    const heading = await screen.findByRole('heading', { level: 4 })
    expect(heading.textContent).toBe(XSS_TITLE)
    expect(container.querySelector('script')).toBeNull()
    expect(container.querySelector('img')).toBeNull()
    expect(container.querySelector('article b')).toBeNull()
    expect(screen.getByText(/<img src="x" onerror="alert\(1\)">/)).toBeTruthy()
  })

  it('promena jezika menja tekst, a revizija ostaje ista', async () => {
    stubServer(student)
    render(<LabView user={null} />)
    openLab(DEMO_LAB_ID)
    expect((await screen.findByRole('heading', { level: 4 })).textContent).toBe('Bezbedna konfiguracija veb servera')
    const revisionSr = screen.getByText(/b2c4e6a8-/).textContent

    fireEvent.click(screen.getByRole('radio', { name: 'English' }))

    expect((await screen.findByRole('heading', { level: 4, name: 'Secure web server configuration' })).getAttribute('id')).toBe('labs-content-title')
    expect(screen.getByRole('article').getAttribute('lang')).toBe('en')
    expect(screen.getByText(/b2c4e6a8-/).textContent).toBe(revisionSr)
  })

  it('kad prevod ne postoji, jasno piše da je prikazan srpski', async () => {
    stubServer(student)
    render(<LabView user={null} />)
    fireEvent.click(screen.getByRole('radio', { name: 'English' }))
    openLab(DEMO_XSS_LAB_ID)

    expect((await screen.findByRole('status')).textContent).toContain('Prikazan je podrazumevani tekst na srpskom')
    expect(screen.getByRole('article').getAttribute('lang')).toBe('sr')
  })

  it('bez prijave: poruka 401, link na prijavu, bez sadržaja', async () => {
    stubServer(null)
    render(<LabView user={null} />)
    openLab(DEMO_LAB_ID)

    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toContain('Niste prijavljeni')
    expect(alert.textContent).toContain('HTTP 401')
    expect(screen.getByRole('link', { name: 'Prijavite se' }).getAttribute('href')).toBe('/login')
    expect(screen.queryByRole('article')).toBeNull()
  })

  it('tuđa ili nepostojeća laboratorija: ista poruka 404, bez sadržaja', async () => {
    stubServer(student)
    render(<LabView user={null} />)
    openLab('00000000-0000-0000-0000-000000000000')

    const alert = await screen.findByRole('alert')
    expect(alert.textContent).toContain('Laboratorija ne postoji ili nemate pristup')
    expect(alert.textContent).toContain('HTTP 404')
    expect(screen.queryByRole('article')).toBeNull()
  })

  it('ne šalje test identitet: LAB-07 prima samo pravu sesiju', async () => {
    const sentHeaders = stubServer(student)
    render(<LabView user={student} />)
    openLab(DEMO_LAB_ID)
    await screen.findByRole('article')

    expect(sentHeaders.length).toBeGreaterThan(0)
    expect(sentHeaders.every(h => h[TEST_USER_HEADER] === undefined)).toBe(true)
  })

  it('prazan ID se ne šalje serveru', () => {
    const fetchMock = vi.fn()
    vi.stubGlobal('fetch', fetchMock)
    render(<LabView user={null} />)
    openLab('   ')

    expect(fetchMock).not.toHaveBeenCalled()
    expect(screen.getByRole('alert').textContent).toContain('Unesite ID laboratorije')
  })

  it('pristupačnost: sva polja i dugmad imaju ime koje čitač ekrana čita', () => {
    render(<LabView user={null} />)
    expect(screen.getByRole('textbox', { name: 'ID laboratorije' })).toBeTruthy()
    expect(screen.getByRole('group', { name: 'Jezik' })).toBeTruthy()
    expect(screen.getByRole('radio', { name: 'Srpski' })).toBeTruthy()
    expect(screen.getByRole('radio', { name: 'English' })).toBeTruthy()
    expect(screen.getByRole('button', { name: 'Prikaži laboratoriju' }).getAttribute('type')).toBe('submit')
  })
})
