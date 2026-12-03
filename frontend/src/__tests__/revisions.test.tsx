import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { session, setFetcher } from '../api/http'
import { runRevisionAction, type Decision, type RevisionDetail } from '../api/revisions'
import { DecisionHistory, personName } from '../components/RevisionBits'
import RevisionDetailPage from '../pages/RevisionDetailPage'
import RevisionListPage from '../pages/RevisionListPage'

const base: RevisionDetail = {
  id: 'r1', labId: 'l1', labTitle: 'SQL lab', courseId: 'c1', courseName: 'OIB',
  status: 'InReview', revisionNumber: null, author: { id: 'a', displayName: 'Ana' },
  submittedAt: '2026-11-02T10:00:00Z', updatedAt: '2026-11-02T10:00:00Z',
  contentHash: 'sha256:abcdef1234567890', rowVersion: 'v1',
  policy: { requiresSeparateApprover: true }, allowedActions: ['approve', 'return'], decisions: [],
}

type Call = { url: string; init?: RequestInit }
function server(routes: (c: Call) => Response | Promise<Response>) {
  const calls: Call[] = []
  setFetcher(async (url, init) => { calls.push({ url, init }); return routes({ url, init }) })
  return calls
}
const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status })
const bodyOf = (c: Call) => JSON.parse(String(c.init?.body))
const headersOf = (c: Call) => c.init?.headers as Record<string, string>

beforeEach(() => session.set(null))
afterEach(cleanup)

describe('runRevisionAction (REV-05 ugovor)', () => {
  it('salje rowVersion, contentHash, trimovan komentar i Idempotency-Key (sesija je kolacic)', async () => {
    const calls = server(() => json(200, base))
    await runRevisionAction(base, 'return', 'key-1', '  dopuni hint  ')
    expect(calls[0].url).toBe('/api/revisions/r1/return')
    expect(calls[0].init?.method).toBe('POST')
    expect(bodyOf(calls[0])).toEqual({ rowVersion: 'v1', contentHash: 'sha256:abcdef1234567890', comment: 'dopuni hint' })
    expect(headersOf(calls[0])['Idempotency-Key']).toBe('key-1')
    expect(headersOf(calls[0]).Authorization).toBeUndefined()
  })
  it('obrazlozenje ide uz approve (opciono) i return, nikad uz submit; prazno se ne salje', async () => {
    const calls = server(() => json(200, base))
    await runRevisionAction(base, 'approve', 'k1', '  sve provereno  ')
    await runRevisionAction(base, 'approve', 'k2', '   ')
    await runRevisionAction(base, 'submit', 'k3', 'nesto')
    expect(bodyOf(calls[0]).comment).toBe('sve provereno')
    expect(bodyOf(calls[1]).comment).toBeUndefined()
    expect(bodyOf(calls[2]).comment).toBeUndefined()
  })
  it('enkoduje ID u putanji (bez path traversal-a)', async () => {
    const calls = server(() => json(200, base))
    await runRevisionAction({ ...base, id: '../admin' }, 'submit', 'k')
    expect(calls[0].url).toBe('/api/revisions/..%2Fadmin/submit')
  })
})

async function openDetail(detail: RevisionDetail, onCommand: (c: Call) => Response) {
  const calls = server(c => (c.init?.method === 'POST' ? onCommand(c) : json(200, detail)))
  render(<RevisionDetailPage revisionId={detail.id} onBack={() => {}} />)
  await screen.findByText(detail.labTitle)
  return calls
}

const approveBtn = () => screen.getByText('Odobri i objavi') as HTMLButtonElement
const returnBtn = () => screen.getByText('Vrati na doradu') as HTMLButtonElement
const reason = () => screen.getByRole('textbox') as HTMLTextAreaElement
const posts = (calls: Call[]) => calls.filter(c => c.init?.method === 'POST')
const confirmBtn = () => screen.getByText('Potvrdi objavu') as HTMLButtonElement
async function approveAndConfirm() {
  fireEvent.click(approveBtn())
  await act(async () => { fireEvent.click(confirmBtn()) })
}

describe('RevisionDetailPage (REV-05: odluka direktno sa stranice izmene)', () => {
  it('panel za odluku je odmah otvoren: obrazlozenje + Odobri + Vrati', async () => {
    await openDetail(base, () => json(200, base))
    expect(screen.getByRole('group', { name: 'Odluka o reviziji' })).toBeTruthy()
    expect(reason()).toBeTruthy()
    expect(approveBtn().disabled).toBe(false)
    expect(screen.queryByText('Potvrdi odobrenje i objavi')).toBeNull()
  })

  it('odobrenje trazi potvrdu: pre potvrde nema zahteva, posle potvrde tacno jedan', async () => {
    const calls = await openDetail(base, () => json(200, base))
    fireEvent.click(approveBtn())
    expect(screen.getByRole('alertdialog', { name: 'Potvrda objave' }).textContent).toContain('nepovratna')
    expect(posts(calls)).toHaveLength(0)
    await act(async () => { fireEvent.click(confirmBtn()) })
    expect(posts(calls)).toHaveLength(1)
    expect(posts(calls)[0].url).toBe('/api/revisions/r1/approve')
  })

  it('Odustani zatvara potvrdu bez zahteva', async () => {
    const calls = await openDetail(base, () => json(200, base))
    fireEvent.click(approveBtn())
    fireEvent.click(screen.getByText('Odustani'))
    expect(screen.queryByText('Potvrdi objavu')).toBeNull()
    expect(approveBtn()).toBeTruthy()
    expect(posts(calls)).toHaveLength(0)
  })

  it('potvrda prikazuje obrazlozenje koje ide uz odobrenje, a izmena teksta ponistava potvrdu', async () => {
    const calls = await openDetail(base, () => json(200, base))
    fireEvent.change(reason(), { target: { value: 'Razlog za vracanje' } })
    fireEvent.click(approveBtn())
    expect(screen.getByRole('alertdialog').textContent).toContain('Razlog za vracanje')
    fireEvent.change(reason(), { target: { value: 'Drugi tekst' } })
    expect(screen.queryByText('Potvrdi objavu')).toBeNull()
    expect(posts(calls)).toHaveLength(0)
  })

  it('vracanje ostaje jedan klik, bez potvrde', async () => {
    const calls = await openDetail(base, () => json(200, base))
    fireEvent.change(reason(), { target: { value: 'Zadatak 2 nema hint.' } })
    await act(async () => { fireEvent.click(returnBtn()) })
    expect(posts(calls)).toHaveLength(1)
    expect(screen.queryByText('Potvrdi objavu')).toBeNull()
  })

  it('posle mrezne greske ponovljena potvrda salje ISTI Idempotency-Key', async () => {
    let n = 0
    const calls = server(c => {
      if (c.init?.method !== 'POST') return json(200, base)
      if (++n === 1) throw new TypeError('offline')
      return json(200, base)
    })
    render(<RevisionDetailPage revisionId="r1" onBack={() => {}} />)
    await screen.findByText('SQL lab')
    await approveAndConfirm()
    expect(screen.getByRole('alert').textContent).toContain('Server nije dostupan')
    await approveAndConfirm()
    expect(posts(calls)).toHaveLength(2)
    expect(headersOf(posts(calls)[0])['Idempotency-Key']).toBe(headersOf(posts(calls)[1])['Idempotency-Key'])
  })

  it('odobrenje salje upisano obrazlozenje', async () => {
    const calls = await openDetail(base, () => json(200, base))
    fireEvent.change(reason(), { target: { value: 'Hint dodat, evaluator proverava UNION.' } })
    await approveAndConfirm()
    expect(posts(calls)).toHaveLength(1)
    expect(posts(calls)[0].url).toBe('/api/revisions/r1/approve')
    expect(bodyOf(posts(calls)[0]).comment).toBe('Hint dodat, evaluator proverava UNION.')
  })

  it('odobrenje bez obrazlozenja je dozvoljeno i ne salje polje comment', async () => {
    const calls = await openDetail(base, () => json(200, base))
    await approveAndConfirm()
    expect(bodyOf(posts(calls)[0]).comment).toBeUndefined()
  })

  it('vracanje ne moze bez obrazlozenja (ni samo sa razmacima)', async () => {
    const calls = await openDetail(base, () => json(200, base))
    expect(returnBtn().disabled).toBe(true)
    fireEvent.change(reason(), { target: { value: '   ' } })
    expect(returnBtn().disabled).toBe(true)
    fireEvent.change(reason(), { target: { value: 'Zadatak 2 nema hint.' } })
    expect(returnBtn().disabled).toBe(false)
    await act(async () => { fireEvent.click(returnBtn()) })
    expect(bodyOf(posts(calls)[0]).comment).toBe('Zadatak 2 nema hint.')
  })

  it('predugacko obrazlozenje blokira obe odluke', async () => {
    await openDetail(base, () => json(200, base))
    fireEvent.change(reason(), { target: { value: 'x'.repeat(1001) } })
    expect(approveBtn().disabled).toBe(true)
    expect(returnBtn().disabled).toBe(true)
  })

  it('prikazuje samo radnje iz allowedActions', async () => {
    await openDetail({ ...base, allowedActions: ['submit'], status: 'Draft' }, () => json(200, base))
    expect(screen.queryByText('Predaj na pregled')).not.toBeNull()
    expect(screen.queryByText('Odobri i objavi')).toBeNull()
    expect(screen.queryByText('Vrati na doradu')).toBeNull()
    expect(screen.queryByRole('textbox')).toBeNull()
  })

  it('ako je dozvoljeno samo vracanje, nema dugmeta za odobrenje', async () => {
    await openDetail({ ...base, allowedActions: ['return'] }, () => json(200, base))
    expect(screen.queryByText('Odobri i objavi')).toBeNull()
    expect(screen.getByText('Vrati na doradu')).toBeTruthy()
  })

  it('autor bez prava vidi poruku da nema radnji', async () => {
    await openDetail({ ...base, allowedActions: [] }, () => json(200, base))
    expect(screen.getByText('Nemate dostupnih radnji nad ovom revizijom.')).toBeTruthy()
  })

  it('posle uspesne odluke polje za obrazlozenje se prazni, a odluka se vidi u istoriji', async () => {
    const published: RevisionDetail = {
      ...base, status: 'Published', revisionNumber: 3, allowedActions: [],
      decisions: [{ id: 'd1', type: 'Approved', actor: { id: 'p', displayName: 'teacher@example.com' }, at: '2026-11-02T11:00:00Z', comment: 'Sve provereno.', contentHash: base.contentHash, revisionNumber: 3 }],
    }
    await openDetail(base, () => json(200, published))
    fireEvent.change(reason(), { target: { value: 'Sve provereno.' } })
    await approveAndConfirm()
    expect(screen.getByRole('status').textContent).toContain('objavljena')
    expect(screen.getByText('revizija br. 3')).toBeTruthy()
    expect(screen.getByText('Objavljena')).toBeTruthy()
    expect(screen.getByText('teacher@example.com')).toBeTruthy()
    expect(screen.getByText('Sve provereno.')).toBeTruthy()
  })

  it('greska bez poruke (samo code, kao u pravom API-ju) dobija razumljiv tekst', async () => {
    await openDetail(base, () => json(409, { code: 'policy_missing' }))
    await approveAndConfirm()
    expect(screen.getByRole('alert').textContent).toContain('politiku objave')
  })

  it('403 self_approval_forbidden prikazuje jasnu poruku', async () => {
    await openDetail(base, () => json(403, { code: 'self_approval_forbidden', message: 'x' }))
    await approveAndConfirm()
    expect(screen.getByRole('alert').textContent).toContain('Ne možete odobriti sopstvenu reviziju')
  })

  it('409 revision_changed nudi osvezavanje koje ponovo ucitava reviziju', async () => {
    const calls = await openDetail(base, () => json(409, { code: 'revision_changed', message: 'x' }))
    await approveAndConfirm()
    expect(screen.getByRole('alert').textContent).toContain('izmenjena')
    const gets = () => calls.filter(c => (c.init?.method ?? 'GET') === 'GET').length
    const before = gets()
    await act(async () => { fireEvent.click(screen.getByText('Osveži reviziju')) })
    expect(gets()).toBe(before + 1)
  })

  it('422 prikazuje greske validacije (REV-02)', async () => {
    await openDetail(base, () => json(422, { code: 'validation_failed', message: 'x', errors: [{ field: 'evaluator', message: 'Nije registrovan.' }] }))
    await approveAndConfirm()
    expect(screen.getByRole('alert').textContent).toContain('Nije registrovan.')
  })

  it('posle mrezne greske ponovni pokusaj koristi ISTI Idempotency-Key', async () => {
    let n = 0
    const calls = server(c => {
      if (c.init?.method !== 'POST') return json(200, base)
      if (++n === 1) throw new TypeError('offline')
      return json(200, { ...base, status: 'Draft', allowedActions: [] })
    })
    render(<RevisionDetailPage revisionId="r1" onBack={() => {}} />)
    await screen.findByText('SQL lab')
    fireEvent.change(reason(), { target: { value: 'dopuni' } })
    await act(async () => { fireEvent.click(returnBtn()) })
    expect(screen.getByRole('alert').textContent).toContain('Server nije dostupan')
    await act(async () => { fireEvent.click(returnBtn()) })
    expect(posts(calls)).toHaveLength(2)
    expect(headersOf(posts(calls)[0])['Idempotency-Key']).toBe(headersOf(posts(calls)[1])['Idempotency-Key'])
  })

  it('izmenjeno obrazlozenje posle mrezne greske je nova namera i dobija NOV Idempotency-Key', async () => {
    let n = 0
    const calls = server(c => {
      if (c.init?.method !== 'POST') return json(200, base)
      if (++n === 1) throw new TypeError('offline')
      return json(200, base)
    })
    render(<RevisionDetailPage revisionId="r1" onBack={() => {}} />)
    await screen.findByText('SQL lab')
    fireEvent.change(reason(), { target: { value: 'prvo' } })
    await approveAndConfirm()
    fireEvent.change(reason(), { target: { value: 'drugo' } })
    await approveAndConfirm()
    expect(headersOf(posts(calls)[0])['Idempotency-Key']).not.toBe(headersOf(posts(calls)[1])['Idempotency-Key'])
  })

  it('404 prikazuje poruku bez detalja o reviziji', async () => {
    server(() => json(404, { code: 'not_found', message: 'x' }))
    render(<RevisionDetailPage revisionId="tudja" onBack={() => {}} />)
    expect((await screen.findByRole('alert')).textContent).toContain('ne postoji ili nemate pristup')
  })
})

const decision = (over: Partial<Decision>): Decision => ({
  id: 'd', type: 'Returned', actor: { id: 'p', displayName: 'teacher@example.com' },
  at: '2026-11-05T10:00:00Z', comment: null, contentHash: base.contentHash, revisionNumber: null, ...over,
})

describe('DecisionHistory (REV-05: ko, kada i zasto)', () => {
  it('za svaku odluku prikazuje ko, kada i obrazlozenje', () => {
    render(<DecisionHistory decisions={[decision({ type: 'Returned', comment: 'Zadatak 2 nema hint.' })]} />)
    const item = screen.getByRole('listitem')
    expect(within(item).getByText('Vraćena na doradu')).toBeTruthy()
    expect(within(item).getByText('teacher@example.com')).toBeTruthy()
    expect(within(item).getByText('Zadatak 2 nema hint.')).toBeTruthy()
    expect(item.querySelector('time')?.getAttribute('dateTime')).toBe('2026-11-05T10:00:00Z')
  })

  it('odobrenje bez obrazlozenja to jasno kaze, a predaja nema red za obrazlozenje', () => {
    render(<DecisionHistory decisions={[
      decision({ id: 'a', type: 'Submitted', at: '2026-11-05T09:00:00Z' }),
      decision({ id: 'b', type: 'Approved', revisionNumber: 4, at: '2026-11-05T10:00:00Z' }),
    ]} />)
    expect(screen.getAllByText('Bez obrazloženja.')).toHaveLength(1)
    expect(screen.getByText('revizija br. 4')).toBeTruthy()
  })

  it('najnovija odluka je prva', () => {
    render(<DecisionHistory decisions={[
      decision({ id: 'old', type: 'Submitted', at: '2026-11-01T10:00:00Z' }),
      decision({ id: 'new', type: 'Approved', at: '2026-11-03T10:00:00Z' }),
    ]} />)
    const items = screen.getAllByRole('listitem')
    expect(within(items[0]).getByText('Odobrena i objavljena')).toBeTruthy()
  })

  it('trenutni korisnik je oznacen sa (vi)', () => {
    render(<DecisionHistory currentUserId="P" decisions={[decision({ actor: { id: 'p', displayName: 'teacher@example.com' } })]} />)
    expect(screen.getByText('(vi)')).toBeTruthy()
  })

  it('dok API vraca samo ID kao ime, prikazuje se skraceni ID umesto dugog GUID-a', () => {
    const id = '44444444-4444-4444-4444-444444444444'
    expect(personName({ id, displayName: id })).toBe('korisnik 44444444…')
    expect(personName({ id, displayName: 'teacher@example.com' })).toBe('teacher@example.com')
  })

  it('obrazlozenje se prikazuje kao tekst, ne kao HTML', () => {
    const evil = '<img src=x onerror="alert(1)">'
    render(<DecisionHistory decisions={[decision({ comment: evil })]} />)
    expect(screen.getByText(evil)).toBeTruthy()
    expect(document.querySelector('img')).toBeNull()
  })
})

describe('RevisionListPage', () => {
  it('prikazuje praznu listu i greske', async () => {
    render(<RevisionListPage title="T" emptyText="Prazno" load={async () => ({ ok: true, data: [] })} onOpen={() => {}} />)
    expect(await screen.findByText('Prazno')).toBeTruthy()
    cleanup()
    render(<RevisionListPage title="T" emptyText="Prazno" load={async () => ({ ok: false, error: { status: 500, code: 'x', message: 'Pukao server' } })} onOpen={() => {}} />)
    expect((await screen.findByRole('alert')).textContent).toBe('Pukao server')
  })
  it('klik na Otvori prosledjuje ID', async () => {
    const onOpen = vi.fn()
    render(<RevisionListPage title="T" emptyText="-" load={async () => ({ ok: true, data: [base] })} onOpen={onOpen} />)
    fireEvent.click(await screen.findByLabelText('Otvori SQL lab'))
    await waitFor(() => expect(onOpen).toHaveBeenCalledWith('r1'))
  })
})