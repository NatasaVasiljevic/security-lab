import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { setFetcher } from '../api/http'
import { authoringErrorMessage, createDraftFromTemplate, listTemplates } from '../api/authoring'
import { searchLabs, type LabSummary } from '../api/labs'
import AuthoringSection from '../components/authoring/AuthoringSection'
import TemplateDetailPage from '../pages/TemplateDetailPage'
import TemplateListPage from '../pages/TemplateListPage'
import type { LabDraft, LabTemplate } from '../types/authoring'

// Spisak laboratorija dolazi iz LAB modula (searchLabs); ovde se zamenjuje, a authoring pozivi idu kroz setFetcher.
vi.mock('../api/labs', async importOriginal => {
  const actual = await importOriginal<typeof import('../api/labs')>()
  return { ...actual, searchLabs: vi.fn() }
})
const searchLabsMock = vi.mocked(searchLabs)

const sablon: LabTemplate = { id: 't1', name: 'allow-deny', title: 'Allow / Deny', goal: 'Cilj šablona', type: 'AccessControl' }
const drugi: LabTemplate = { id: 't2', name: 'logovi', title: 'Analiza logova', goal: 'Cilj logova', type: 'LogAnalysis' }
const nacrt: LabDraft = {
  id: 'd1', sourceTemplateId: 't1', ownerId: 'o1', status: 'Draft', version: 1,
  title: sablon.title, goal: sablon.goal, type: sablon.type,
}
const lab1: LabSummary = { id: 'l1', title: 'Lab jedan', status: 'Draft', createdAt: '2026-01-01T00:00:00Z' }
const lab2: LabSummary = { id: 'l2', title: 'Lab dva', status: 'Draft', createdAt: '2026-01-02T00:00:00Z' }

type Call = { url: string; init?: RequestInit }
function server(routes: (c: Call) => Response | Promise<Response>) {
  const calls: Call[] = []
  setFetcher(async (url, init) => { calls.push({ url, init }); return routes({ url, init }) })
  return calls
}
const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status })
const posts = (calls: Call[]) => calls.filter(c => c.init?.method === 'POST')
const bodyOf = (c: Call) => JSON.parse(String(c.init?.body))

beforeEach(() => {
  searchLabsMock.mockReset()
  searchLabsMock.mockResolvedValue({ kind: 'ok', items: [lab1, lab2], truncated: false })
})
afterEach(cleanup)

describe('API klijent za sablone (AUT-06 ugovor)', () => {
  it('listTemplates salje GET i vraca samo niz sablona iz omota', async () => {
    const calls = server(() => json(200, { templates: [sablon], correlationId: 'c1' }))
    const r = await listTemplates()
    expect(calls[0].url).toBe('/api/authoring/templates')
    expect(calls[0].init?.method).toBe('GET')
    expect(r.ok).toBe(true)
    if (r.ok) expect(r.data).toEqual([sablon])
  })

  it('listTemplates prosledjuje gresku 403', async () => {
    server(() => json(403, { error: 'forbidden', correlationId: 'c2' }))
    const r = await listTemplates()
    expect(r.ok).toBe(false)
    if (!r.ok) expect(r.error.status).toBe(403)
  })

  it('createDraftFromTemplate salje POST sa telom { labId } i vraca nacrt sa novim ID-jem', async () => {
    const calls = server(() => json(201, { ...nacrt, correlationId: 'c3' }))
    const r = await createDraftFromTemplate('t1', 'l1')
    expect(calls[0].url).toBe('/api/authoring/templates/t1/drafts')
    expect(calls[0].init?.method).toBe('POST')
    expect(bodyOf(calls[0])).toEqual({ labId: 'l1' })
    expect(r.ok).toBe(true)
    if (r.ok) {
      expect(r.data.id).not.toBe('t1')
      expect(r.data.sourceTemplateId).toBe('t1')
    }
  })

  it('telo zahteva nosi samo labId: ID, vlasnik i sadrzaj ostaju serveru', async () => {
    const calls = server(() => json(201, nacrt))
    await createDraftFromTemplate('t1', 'l1')
    expect(Object.keys(bodyOf(calls[0]))).toEqual(['labId'])
  })

  it('enkoduje ID u putanji (bez path traversal-a)', async () => {
    const calls = server(() => json(201, nacrt))
    await createDraftFromTemplate('../admin', 'l1')
    expect(calls[0].url).toBe('/api/authoring/templates/..%2Fadmin/drafts')
  })

  it('mrezna greska se prepoznaje', async () => {
    server(() => { throw new TypeError('offline') })
    const r = await createDraftFromTemplate('t1', 'l1')
    expect(r.ok).toBe(false)
    if (!r.ok) expect(r.error.code).toBe('network_error')
  })

  it('kod greske iz polja error stize do klijenta (laboratory_not_found)', async () => {
    server(() => json(404, { error: 'laboratory_not_found', correlationId: 'c4' }))
    const r = await createDraftFromTemplate('t1', 'nepoznata')
    expect(r.ok).toBe(false)
    if (!r.ok) {
      expect(r.error.status).toBe(404)
      expect(r.error.code).toBe('laboratory_not_found')
    }
  })

  it.each([
    [400, 'http_400', 'Zahtev nije ispravan. Izaberite laboratoriju i pokušajte ponovo.'],
    [401, 'http_401', 'Niste prijavljeni.'],
    [403, 'http_403', 'Samo autori mogu da kreiraju zadatke iz šablona.'],
    [404, 'http_404', 'Šablon ne postoji.'],
    [404, 'template_not_found', 'Šablon ne postoji.'],
    [404, 'laboratory_not_found', 'Laboratorija ne postoji ili nemate pravo da je koristite.'],
    [409, 'http_409', 'Za ovu laboratoriju već postoji nacrt. Izaberite drugu laboratoriju.'],
  ])('authoringErrorMessage za status %i i kod %s', (status, code, poruka) => {
    expect(authoringErrorMessage({ status, code, message: 'x' })).toBe(poruka)
  })

  it('authoringErrorMessage za ostale statuse vraca poruku iz greske', () => {
    expect(authoringErrorMessage({ status: 500, code: 'http_500', message: 'Došlo je do greške.' }))
      .toBe('Došlo je do greške.')
  })
})

describe('TemplateListPage', () => {
  it('prikazuje sablone iz odgovora', async () => {
    server(() => json(200, { templates: [sablon, drugi], correlationId: 'c' }))
    render(<TemplateListPage onOpen={() => {}} />)
    expect(await screen.findByText('Allow / Deny')).toBeTruthy()
    expect(screen.getByText('Analiza logova')).toBeTruthy()
  })

  it('prikazuje praznu listu', async () => {
    server(() => json(200, { templates: [], correlationId: 'c' }))
    render(<TemplateListPage onOpen={() => {}} />)
    expect(await screen.findByText('Nema dostupnih šablona.')).toBeTruthy()
  })

  it.each([
    [401, 'Niste prijavljeni.'],
    [403, 'Samo autori mogu da kreiraju zadatke iz šablona.'],
  ])('status %i prikazuje jasnu poruku', async (status, poruka) => {
    server(() => json(status, { error: 'x', correlationId: 'c' }))
    render(<TemplateListPage onOpen={() => {}} />)
    expect((await screen.findByRole('alert')).textContent).toBe(poruka)
  })

  it('klik na Detalji prosledjuje ceo sablon', async () => {
    server(() => json(200, { templates: [sablon], correlationId: 'c' }))
    const onOpen = vi.fn()
    render(<TemplateListPage onOpen={onOpen} />)
    fireEvent.click(await screen.findByLabelText('Otvori Allow / Deny'))
    await waitFor(() => expect(onOpen).toHaveBeenCalledWith(sablon))
  })
})

// Sacekaj da se spisak laboratorija ucita, pa izaberi laboratoriju.
async function izaberiLaboratoriju(id = 'l1') {
  await screen.findByRole('option', { name: 'Lab jedan' })
  fireEvent.change(screen.getByLabelText('Laboratorija'), { target: { value: id } })
}

async function napraviNacrt() {
  const calls = server(() => json(201, { ...nacrt, correlationId: 'c' }))
  render(<TemplateDetailPage template={sablon} onBack={() => {}} />)
  await izaberiLaboratoriju()
  await act(async () => { fireEvent.click(screen.getByText('Kreiraj zadatak iz šablona')) })
  await screen.findByRole('status')
  return calls
}

describe('TemplateDetailPage', () => {
  it('prikazuje podatke sablona', async () => {
    server(() => json(200, {}))
    render(<TemplateDetailPage template={sablon} onBack={() => {}} />)
    expect(screen.getByText('Allow / Deny')).toBeTruthy()
    expect(screen.getByText('Cilj šablona')).toBeTruthy()
    await screen.findByRole('option', { name: 'Lab jedan' })
  })

  it('klik na Nazad poziva onBack', async () => {
    server(() => json(200, {}))
    const onBack = vi.fn()
    render(<TemplateDetailPage template={sablon} onBack={onBack} />)
    fireEvent.click(screen.getByText('← Nazad na šablone'))
    expect(onBack).toHaveBeenCalledTimes(1)
    await screen.findByRole('option', { name: 'Lab jedan' })
  })

  it('trazi laboratorije preko prave sesije (bez imena i bez test korisnika)', async () => {
    server(() => json(200, {}))
    render(<TemplateDetailPage template={sablon} onBack={() => {}} />)
    await screen.findByRole('option', { name: 'Lab jedan' })
    expect(searchLabsMock).toHaveBeenCalledWith('', null)
    expect(screen.getByRole('option', { name: 'Lab dva' })).toBeTruthy()
  })

  it('dugme je onemoguceno dok laboratorija nije izabrana, i ne salje zahtev', async () => {
    const calls = server(() => json(201, nacrt))
    render(<TemplateDetailPage template={sablon} onBack={() => {}} />)
    await screen.findByRole('option', { name: 'Lab jedan' })
    const dugme = screen.getByText('Kreiraj zadatak iz šablona') as HTMLButtonElement
    expect(dugme.disabled).toBe(true)
    fireEvent.click(dugme)
    expect(posts(calls)).toHaveLength(0)
    fireEvent.change(screen.getByLabelText('Laboratorija'), { target: { value: 'l1' } })
    expect(dugme.disabled).toBe(false)
  })

  it('kreiranje salje POST sa izabranim labId na pravu adresu i prikazuje uspeh', async () => {
    const calls = await napraviNacrt()
    expect(posts(calls)).toHaveLength(1)
    expect(calls[0].url).toBe('/api/authoring/templates/t1/drafts')
    expect(bodyOf(calls[0])).toEqual({ labId: 'l1' })
    expect(screen.getByRole('status').textContent).toContain('Zadatak je kreiran')
  })

  it('salje bas onu laboratoriju koja je izabrana', async () => {
    const calls = server(() => json(201, { ...nacrt, correlationId: 'c' }))
    render(<TemplateDetailPage template={sablon} onBack={() => {}} />)
    await izaberiLaboratoriju('l2')
    await act(async () => { fireEvent.click(screen.getByText('Kreiraj zadatak iz šablona')) })
    await screen.findByRole('status')
    expect(bodyOf(calls[0])).toEqual({ labId: 'l2' })
    expect(screen.getByText('Laboratorija: Lab dva')).toBeTruthy()
  })

  it('novi zadatak ima novi ID, a sablon zadrzava svoj', async () => {
    await napraviNacrt()
    expect(screen.getByText(/Novi ID: d1/)).toBeTruthy()
    expect(screen.getByText(/Izvorni šablon: t1/)).toBeTruthy()
  })

  it('polja novog zadatka su prazna i unos radi', async () => {
    await napraviNacrt()
    const naslov = screen.getByLabelText('Naslov') as HTMLInputElement
    const cilj = screen.getByLabelText('Cilj') as HTMLTextAreaElement
    expect(naslov.value).toBe('')
    expect(cilj.value).toBe('')
    fireEvent.change(naslov, { target: { value: 'Moj naslov' } })
    fireEvent.change(cilj, { target: { value: 'Moj cilj' } })
    expect(naslov.value).toBe('Moj naslov')
    expect(cilj.value).toBe('Moj cilj')
  })

  it('Sacuvaj je onemogucen dok backend ne izlozi izmenu (AUT-01)', async () => {
    await napraviNacrt()
    expect((screen.getByText('Sačuvaj') as HTMLButtonElement).disabled).toBe(true)
  })

  it('Kreiraj jos jedan vraca dugme za kreiranje i trazi novi izbor laboratorije', async () => {
    await napraviNacrt()
    fireEvent.click(screen.getByText('Kreiraj još jedan'))
    expect((screen.getByText('Kreiraj zadatak iz šablona') as HTMLButtonElement).disabled).toBe(true)
    expect((screen.getByLabelText('Laboratorija') as HTMLSelectElement).value).toBe('')
    expect(screen.queryByRole('status')).toBeNull()
  })

  it('dvostruki klik salje samo jedan zahtev', async () => {
    let pusti!: () => void
    const kapija = new Promise<void>(resolve => { pusti = resolve })
    const calls = server(async () => { await kapija; return json(201, { ...nacrt, correlationId: 'c' }) })
    render(<TemplateDetailPage template={sablon} onBack={() => {}} />)
    await izaberiLaboratoriju()
    const dugme = screen.getByText('Kreiraj zadatak iz šablona') as HTMLButtonElement
    fireEvent.click(dugme)
    fireEvent.click(dugme)
    expect(dugme.disabled).toBe(true)
    expect(screen.getByText('Kreiranje…')).toBeTruthy()
    expect(posts(calls)).toHaveLength(1)
    await act(async () => { pusti() })
    await screen.findByRole('status')
    expect(posts(calls)).toHaveLength(1)
  })

  it.each([
    [400, 'invalid_request', 'Izaberite laboratoriju'],
    [403, 'forbidden', 'Samo autori mogu'],
    [404, 'template_not_found', 'Šablon ne postoji'],
    [404, 'laboratory_not_found', 'Laboratorija ne postoji ili nemate pravo'],
    [409, 'draft_exists', 'već postoji nacrt'],
  ])('greska %i (%s) prikazuje poruku, bez uspeha', async (status, kod, deo) => {
    server(() => json(status, { error: kod, correlationId: 'c' }))
    render(<TemplateDetailPage template={sablon} onBack={() => {}} />)
    await izaberiLaboratoriju()
    await act(async () => { fireEvent.click(screen.getByText('Kreiraj zadatak iz šablona')) })
    expect((await screen.findByRole('alert')).textContent).toContain(deo)
    expect(screen.queryByRole('status')).toBeNull()
    expect(screen.getByText('Kreiraj zadatak iz šablona')).toBeTruthy()
  })

  it.each([
    [{ kind: 'unauthenticated' } as const, 'Niste prijavljeni.'],
    [{ kind: 'forbidden' } as const, 'Nemate pravo da vidite laboratorije.'],
    [{ kind: 'error' } as const, 'Spisak laboratorija trenutno nije moguće učitati.'],
  ])('neuspeh ucitavanja laboratorija (%o) prikazuje poruku i ne dozvoljava kreiranje', async (ishod, poruka) => {
    searchLabsMock.mockResolvedValue(ishod)
    const calls = server(() => json(201, nacrt))
    render(<TemplateDetailPage template={sablon} onBack={() => {}} />)
    expect((await screen.findByRole('alert')).textContent).toBe(poruka)
    const dugme = screen.getByText('Kreiraj zadatak iz šablona') as HTMLButtonElement
    expect(dugme.disabled).toBe(true)
    fireEvent.click(dugme)
    expect(posts(calls)).toHaveLength(0)
  })

  it('kad nema laboratorija, objasnjava sta treba uraditi i ne dozvoljava kreiranje', async () => {
    searchLabsMock.mockResolvedValue({ kind: 'ok', items: [], truncated: false })
    server(() => json(201, nacrt))
    render(<TemplateDetailPage template={sablon} onBack={() => {}} />)
    expect(await screen.findByText(/Nema dostupnih laboratorija/)).toBeTruthy()
    expect((screen.getByText('Kreiraj zadatak iz šablona') as HTMLButtonElement).disabled).toBe(true)
  })
})

describe('AuthoringSection', () => {
  it('lista, pa detalji, pa nazad na listu', async () => {
    server(() => json(200, { templates: [sablon], correlationId: 'c' }))
    render(<AuthoringSection />)
    fireEvent.click(await screen.findByLabelText('Otvori Allow / Deny'))
    fireEvent.click(await screen.findByText('← Nazad na šablone'))
    expect(await screen.findByText('Šabloni laboratorija')).toBeTruthy()
  })
})

it('prikazuje obavestenje kada je spisak laboratorija skracen (truncated: true)', async () => {
    searchLabsMock.mockResolvedValue({ kind: 'ok', items: [lab1, lab2], truncated: true })
    server(() => json(200, {}))
    render(<TemplateDetailPage template={sablon} onBack={() => {}} />)
    await screen.findByRole('option', { name: 'Lab jedan' })
    expect(screen.getByRole('note').textContent).toContain('Prikazano je prvih 50 laboratorija')
  })

  it('naknadna pretraga pronalazi laboratoriju van pocetnog spiska i salje njen labId', async () => {
    const lab55: LabSummary = { id: 'l55', title: 'Mrežna bezbednost', status: 'Draft', createdAt: '2026-01-03T00:00:00Z' }
    searchLabsMock
      .mockResolvedValueOnce({ kind: 'ok', items: [lab1, lab2], truncated: true })
      .mockResolvedValueOnce({ kind: 'ok', items: [lab55], truncated: false })

    const calls = server(() => json(201, { ...nacrt, correlationId: 'c' }))
    render(<TemplateDetailPage template={sablon} onBack={() => {}} />)
    await screen.findByRole('option', { name: 'Lab jedan' })

    fireEvent.change(screen.getByLabelText('Pretraga laboratorija'), { target: { value: 'Mrežna' } })

    await waitFor(() => {
      expect(searchLabsMock).toHaveBeenLastCalledWith('Mrežna', null)
    })
    await screen.findByRole('option', { name: 'Mrežna bezbednost' })
    expect(screen.queryByRole('note')).toBeNull()

    fireEvent.change(screen.getByLabelText('Laboratorija'), { target: { value: 'l55' } })
    await act(async () => { fireEvent.click(screen.getByText('Kreiraj zadatak iz šablona')) })
    await screen.findByRole('status')

    expect(bodyOf(calls[0])).toEqual({ labId: 'l55' })
    expect(screen.getByText('Laboratorija: Mrežna bezbednost')).toBeTruthy()
  })

  
describe('izbor laboratorije posle promene pretrage (regresija)', () => {
  const pretrazi = (upit: string) =>
    fireEvent.change(screen.getByLabelText('Pretraga laboratorija'), { target: { value: upit } })

  beforeEach(() => {
    // Rezultat zavisi od upita: prazan upit = obe laboratorije, 'dva' = samo Lab dva, ostalo = nista.
    searchLabsMock.mockImplementation(async upit => ({
      kind: 'ok',
      items: upit === '' ? [lab1, lab2] : upit === 'dva' ? [lab2] : [],
      truncated: false,
    }))
  })

  it('izabrana laboratorija koja nestane iz rezultata se ponistava, a kreiranje je onemoguceno', async () => {
    const calls = server(() => json(201, { ...nacrt, correlationId: 'c' }))
    render(<TemplateDetailPage template={sablon} onBack={() => {}} />)
    await izaberiLaboratoriju('l1')

    pretrazi('dva')
    await waitFor(() => expect(screen.queryByRole('option', { name: 'Lab jedan' })).toBeNull())

    expect((screen.getByLabelText('Laboratorija') as HTMLSelectElement).value).toBe('')
    const dugme = screen.getByText('Kreiraj zadatak iz šablona') as HTMLButtonElement
    expect(dugme.disabled).toBe(true)
    fireEvent.click(dugme)
    expect(posts(calls)).toHaveLength(0)
  })

  it('ponistena laboratorija se ne vraca sama kad se pretraga obrise', async () => {
    server(() => json(201, nacrt))
    render(<TemplateDetailPage template={sablon} onBack={() => {}} />)
    await izaberiLaboratoriju('l1')

    pretrazi('dva')
    await waitFor(() => expect(screen.queryByRole('option', { name: 'Lab jedan' })).toBeNull())
    pretrazi('')
    await screen.findByRole('option', { name: 'Lab jedan' })

    expect((screen.getByLabelText('Laboratorija') as HTMLSelectElement).value).toBe('')
    expect((screen.getByText('Kreiraj zadatak iz šablona') as HTMLButtonElement).disabled).toBe(true)
  })

  it('laboratorija koja je i dalje u rezultatima ostaje izabrana i salje se njen labId', async () => {
    const calls = server(() => json(201, { ...nacrt, correlationId: 'c' }))
    render(<TemplateDetailPage template={sablon} onBack={() => {}} />)
    await izaberiLaboratoriju('l2')

    pretrazi('dva')
    await waitFor(() => expect(screen.queryByRole('option', { name: 'Lab jedan' })).toBeNull())

    expect((screen.getByLabelText('Laboratorija') as HTMLSelectElement).value).toBe('l2')
    await act(async () => { fireEvent.click(screen.getByText('Kreiraj zadatak iz šablona')) })
    await screen.findByRole('status')
    expect(bodyOf(calls[0])).toEqual({ labId: 'l2' })
    expect(screen.getByText('Laboratorija: Lab dva')).toBeTruthy()
  })
})