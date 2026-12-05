import { afterEach, describe, expect, it, vi } from 'vitest'
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { EditTaskForm } from './EditTaskForm'

const task = {
  id: 'task-42',
  labId: 'lab-42',
  sourceTemplateId: null,
  ownerId: '11111111-1111-1111-1111-111111111111',
  status: 'Draft',
  version: 3,
  title: 'Početni naslov',
  goal: 'Početni opis',
  type: 'AccessControl',
  correlationId: 'test-correlation',
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

function prepareWrite(status = 200) {
  const fetchMock = vi.fn()
    .mockResolvedValueOnce(new Response(JSON.stringify(task), { status: 200 }))
    .mockResolvedValueOnce(new Response(status === 200 ? JSON.stringify({
      ...task,
      title: 'Novi naslov',
      goal: 'Novi opis',
      type: 'LogAnalysis',
      version: 4,
    }) : null, { status }))
  vi.stubGlobal('fetch', fetchMock)
  return fetchMock
}

describe('AUT-01 EditTaskForm', () => {
  it('prikazuje neuspeh API čuvanja umesto lažnog uspeha', async () => {
    prepareWrite(403)
    render(<EditTaskForm taskId={task.id} />)
    await screen.findByDisplayValue(task.title)
    fireEvent.click(screen.getByRole('button', { name: 'Sačuvaj izmene' }))
    expect((await screen.findByRole('alert')).textContent).toContain('HTTP 403')
    expect(screen.queryByText(/uspešno sačuvane/i)).toBeNull()
  })

  it('mrežna greška nikada nije prikazana kao uspešno čuvanje', async () => {
    const fetchMock = vi.fn().mockResolvedValueOnce(new Response(JSON.stringify(task), { status: 200 }))
      .mockRejectedValueOnce(new Error('Mreža nije dostupna'))
    vi.stubGlobal('fetch', fetchMock)
    render(<EditTaskForm taskId={task.id} />)
    await screen.findByDisplayValue(task.title)
    fireEvent.click(screen.getByRole('button', { name: 'Sačuvaj izmene' }))
    expect((await screen.findByRole('alert')).textContent).toContain('Mreža nije dostupna')
    expect(screen.queryByText(/uspešno sačuvane/i)).toBeNull()
  })

  it('potvrđuje čuvanje tek kada ga server potvrdi i ID ostaje neizmenjen', async () => {
    const fetchMock = prepareWrite()
    render(<EditTaskForm taskId={task.id} />)
    await screen.findByDisplayValue(task.title)
    fireEvent.change(screen.getByLabelText('Naslov zadatka'), { target: { value: 'Novi naslov' } })
    fireEvent.change(screen.getByLabelText('Opis zadatka'), { target: { value: 'Novi opis' } })
    fireEvent.change(screen.getByLabelText('Tip zadatka'), { target: { value: 'LogAnalysis' } })
    fireEvent.click(screen.getByRole('button', { name: 'Sačuvaj izmene' }))
    expect((await screen.findByText('Izmene su uspešno sačuvane.')).textContent).toContain('uspešno sačuvane')
    const [, options] = fetchMock.mock.calls[1]
    expect(options.method).toBe('PUT')
    expect(JSON.parse(options.body)).toEqual({
      title: 'Novi naslov',
      goal: 'Novi opis',
      type: 'LogAnalysis',
      expectedVersion: 3,
    })
    expect(fetchMock.mock.calls[0][0]).toBe('/api/authoring/drafts/task-42')
  })

  it('prikazuje formu i grešku kada zadatak ne može da se učita', async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response(null, { status: 404 }))
    vi.stubGlobal('fetch', fetchMock)
    render(<EditTaskForm taskId={task.id} />)
    expect((await screen.findByRole('alert')).textContent).toContain('HTTP 404')
    expect(screen.getByRole('button', { name: 'Sačuvaj izmene' })).toBeTruthy()
    expect(screen.getByLabelText('Naslov zadatka')).toBeTruthy()
  })

  it('ne šalje PUT zahtev kada GET učitavanje zadatka nije uspelo', async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response(null, { status: 404 }))
    vi.stubGlobal('fetch', fetchMock)
    render(<EditTaskForm taskId={task.id} />)
    await screen.findByRole('alert')
    fireEvent.click(screen.getByRole('button', { name: 'Sačuvaj izmene' }))
    expect(fetchMock).toHaveBeenCalledTimes(1)
    expect(fetchMock.mock.calls[0][0]).toBe('/api/authoring/drafts/task-42')
  })

  it('odbija odgovor bez obaveznih polja i ne dozvoljava čuvanje', async () => {
    const fetchMock = vi.fn().mockResolvedValueOnce(new Response(JSON.stringify({}), { status: 200 }))
    vi.stubGlobal('fetch', fetchMock)

    render(<EditTaskForm taskId={task.id} />)

    expect((await screen.findByRole('alert')).textContent).toContain('neispravne podatke')
    fireEvent.click(screen.getByRole('button', { name: 'Sačuvaj izmene' }))
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it('odbija odgovor sa pogrešnim ID-em zadatka', async () => {
    const fetchMock = vi.fn().mockResolvedValueOnce(new Response(JSON.stringify({
      id: 'other-task', title: 'Valid title', goal: 'Valid description', type: 'AccessControl', status: 'Draft', version: 1,
    }), { status: 200 }))
    vi.stubGlobal('fetch', fetchMock)
    render(<EditTaskForm taskId={task.id} />)
    expect((await screen.findByRole('alert')).textContent).toContain('neispravne podatke')
    fireEvent.click(screen.getByRole('button', { name: 'Sačuvaj izmene' }))
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it.each([
    ['ID', { id: 42, title: 'Valid title', goal: 'Valid description', type: 'AccessControl', status: 'Draft', version: 1 }],
    ['naslov', { id: task.id, title: 42, goal: 'Valid description', type: 'AccessControl', status: 'Draft', version: 1 }],
    ['opis', { id: task.id, title: 'Valid title', goal: 42, type: 'AccessControl', status: 'Draft', version: 1 }],
  ])('odbija odgovor kada polje %s ima pogrešan tip', async (_field, payload) => {
    const fetchMock = vi.fn().mockResolvedValueOnce(new Response(JSON.stringify(payload), { status: 200 }))
    vi.stubGlobal('fetch', fetchMock)
    render(<EditTaskForm taskId={task.id} />)
    expect((await screen.findByRole('alert')).textContent).toContain('neispravne podatke')
    fireEvent.click(screen.getByRole('button', { name: 'Sačuvaj izmene' }))
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it('odbija odgovor sa nedozvoljenim tipom zadatka', async () => {
    const fetchMock = vi.fn().mockResolvedValueOnce(new Response(JSON.stringify({
      id: task.id, title: 'Valid title', goal: 'Valid description', type: 'UnknownType', status: 'Draft', version: 1,
    }), { status: 200 }))
    vi.stubGlobal('fetch', fetchMock)
    render(<EditTaskForm taskId={task.id} />)
    expect((await screen.findByRole('alert')).textContent).toContain('neispravne podatke')
    fireEvent.click(screen.getByRole('button', { name: 'Sačuvaj izmene' }))
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it('odbija draft koji nije u statusu Draft', async () => {
    const fetchMock = vi.fn().mockResolvedValueOnce(new Response(JSON.stringify({
      id: task.id, title: 'Valid title', goal: 'Valid description', type: 'AccessControl', status: 'InReview', version: 1,
    }), { status: 200 }))
    vi.stubGlobal('fetch', fetchMock)
    render(<EditTaskForm taskId={task.id} />)
    expect((await screen.findByRole('alert')).textContent).toContain('ne može da se uređuje')
    fireEvent.click(screen.getByRole('button', { name: 'Sačuvaj izmene' }))
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it('prima prazan goal jer je backend draft-u dozvoljen nekompletan sadržaj', async () => {
    const fetchMock = vi.fn().mockResolvedValueOnce(new Response(JSON.stringify({
      id: task.id, title: 'Valid title', goal: '', type: 'AccessControl', status: 'Draft', version: 1,
    }), { status: 200 }))
    vi.stubGlobal('fetch', fetchMock)
    render(<EditTaskForm taskId={task.id} />)
    await screen.findByDisplayValue('Valid title')
    expect(screen.queryByRole('alert')).toBeNull()
  })

  it.each([
    ['naslov duži od 120 znakova', { id: task.id, title: 'a'.repeat(121), goal: '', type: 'AccessControl', status: 'Draft', version: 1 }],
    ['naslov sa kontrolnim znakom', { id: task.id, title: 'Neispravan\0naslov', goal: '', type: 'AccessControl', status: 'Draft', version: 1 }],
    ['opis duži od 2000 znakova', { id: task.id, title: 'Valid title', goal: 'a'.repeat(2001), type: 'AccessControl', status: 'Draft', version: 1 }],
  ])('odbija server odgovor sa %s', async (_caseName, payload) => {
    const fetchMock = vi.fn().mockResolvedValueOnce(new Response(JSON.stringify(payload), { status: 200 }))
    vi.stubGlobal('fetch', fetchMock)
    render(<EditTaskForm taskId={task.id} />)
    expect((await screen.findByRole('alert')).textContent).toContain('neispravne podatke')
    fireEvent.click(screen.getByRole('button', { name: 'Sačuvaj izmene' }))
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it.each([
    ['conflict', 'Verzija nacrta je zastarela'],
    ['draft_not_editable', 'Nacrt više nije moguće uređivati'],
  ])('prikazuje backend 409 grešku za %s bez lažnog uspeha', async (errorCode, expectedText) => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(new Response(JSON.stringify(task), { status: 200 }))
      .mockResolvedValueOnce(new Response(JSON.stringify({ error: errorCode }), { status: 409 }))
    vi.stubGlobal('fetch', fetchMock)
    render(<EditTaskForm taskId={task.id} />)
    await screen.findByDisplayValue(task.title)
    fireEvent.click(screen.getByRole('button', { name: 'Sačuvaj izmene' }))
    expect((await screen.findByRole('alert')).textContent).toContain(expectedText)
    expect(screen.queryByText(/uspešno sačuvane/i)).toBeNull()
  })

  it('odbija nepotpun odgovor ili pogrešnu verziju i ne šalje PUT', async () => {
    const fetchMock = vi.fn().mockResolvedValueOnce(new Response(JSON.stringify({
      id: task.id, title: 'Valid title', goal: '', type: 'AccessControl', status: 'Draft', version: 0,
    }), { status: 200 }))
    vi.stubGlobal('fetch', fetchMock)
    render(<EditTaskForm taskId={task.id} />)
    expect((await screen.findByRole('alert')).textContent).toContain('neispravne podatke')
    fireEvent.click(screen.getByRole('button', { name: 'Sačuvaj izmene' }))
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })
})
