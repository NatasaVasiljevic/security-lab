
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import CourseForm from './CourseForm'

afterEach(() => {
  cleanup()
})

function renderForm(busy = false) {
  const onSave = vi.fn(async () => {})
  const onCancel = vi.fn()

  const view = render(
    <CourseForm
      busy={busy}
      onSave={onSave}
      onCancel={onCancel}
    />,
  )

  return {
    ...view,
    onSave,
    onCancel,
    code: screen.getByLabelText('Šifra kursa *'),
    name: screen.getByLabelText('Naziv kursa *'),
    description: screen.getByLabelText('Opis kursa (opciono)'),
    save: screen.getByRole('button', {
      name: busy ? 'Čuvanje…' : 'Sačuvaj kurs',
    }),
    cancel: screen.getByRole('button', {
      name: 'Otkaži',
    }),
  }
}

describe('CourseForm accessibility and validation', () => {
  it('provides descriptive hints for all fields', () => {
    const { code, name, description } = renderForm()

    expect(code.getAttribute('aria-describedby'))
      .toBe('course-code-hint')

    expect(name.getAttribute('aria-describedby'))
      .toBe('course-name-hint')

    expect(description.getAttribute('aria-describedby'))
      .toBe('course-description-hint')

    expect(document.getElementById('course-code-hint')?.textContent)
      .toContain('32 karaktera')

    expect(document.getElementById('course-name-hint')?.textContent)
      .toContain('200 karaktera')

    expect(document.getElementById('course-description-hint')?.textContent)
      .toContain('4000 karaktera')
  })

  it('initially marks all fields as valid', () => {
    const { code, name, description } = renderForm()

    expect(code.getAttribute('aria-invalid')).toBe('false')
    expect(name.getAttribute('aria-invalid')).toBe('false')
    expect(description.getAttribute('aria-invalid')).toBe('false')
    expect(screen.queryByRole('alert')).toBeNull()
  })

  it('marks and focuses an invalid course code', () => {
    const { code, name, save, onSave } = renderForm()

    fireEvent.change(name, {
      target: { value: 'Novi kurs' },
    })

    fireEvent.click(save)

    expect(code.getAttribute('aria-invalid')).toBe('true')
    expect(name.getAttribute('aria-invalid')).toBe('false')

    expect(document.activeElement).toBe(code)

    expect(screen.getByRole('alert').textContent)
      .toBe('Šifra kursa je obavezna.')

    expect(code.getAttribute('aria-describedby'))
      .toBe('course-code-hint course-form-error')

    expect(onSave).not.toHaveBeenCalled()
  })

  it('marks and focuses an invalid course name', () => {
    const { code, name, save, onSave } = renderForm()

    fireEvent.change(code, {
      target: { value: 'OIB-2026' },
    })

    fireEvent.click(save)

    expect(code.getAttribute('aria-invalid')).toBe('false')
    expect(name.getAttribute('aria-invalid')).toBe('true')

    expect(document.activeElement).toBe(name)

    expect(screen.getByRole('alert').textContent)
      .toBe('Naziv kursa je obavezan.')

    expect(name.getAttribute('aria-describedby'))
      .toBe('course-name-hint course-form-error')

    expect(onSave).not.toHaveBeenCalled()
  })

  it('marks and focuses an oversized description', () => {
    const {
      code,
      name,
      description,
      save,
      onSave,
    } = renderForm()

    fireEvent.change(code, {
      target: { value: 'OIB-2026' },
    })

    fireEvent.change(name, {
      target: { value: 'Novi kurs' },
    })

    fireEvent.change(description, {
      target: { value: 'A'.repeat(4001) },
    })

    fireEvent.click(save)

    expect(description.getAttribute('aria-invalid'))
      .toBe('true')

    expect(document.activeElement).toBe(description)

    expect(screen.getByRole('alert').textContent)
      .toBe('Opis može imati najviše 4000 karaktera.')

    expect(description.getAttribute('aria-describedby'))
      .toBe('course-description-hint course-form-error')

    expect(onSave).not.toHaveBeenCalled()
  })

  it('clears the validation error when its field is edited', () => {
    const { code, save } = renderForm()

    fireEvent.click(save)

    expect(code.getAttribute('aria-invalid')).toBe('true')
    expect(screen.getByRole('alert')).toBeTruthy()

    fireEvent.change(code, {
      target: { value: 'OIB-2026' },
    })

    expect(code.getAttribute('aria-invalid')).toBe('false')
    expect(screen.queryByRole('alert')).toBeNull()

    expect(code.getAttribute('aria-describedby'))
      .toBe('course-code-hint')
  })

  it('preserves the error when an unrelated field is edited', () => {
    const { code, name, save } = renderForm()

    fireEvent.click(save)

    fireEvent.change(name, {
      target: { value: 'Novi kurs' },
    })

    expect(code.getAttribute('aria-invalid')).toBe('true')

    expect(screen.getByRole('alert').textContent)
      .toBe('Šifra kursa je obavezna.')
  })

  it('updates character counters as the user types', () => {
    const { code, name, description } = renderForm()

    fireEvent.change(code, {
      target: { value: 'OIB-2026' },
    })

    fireEvent.change(name, {
      target: { value: 'Novi kurs' },
    })

    fireEvent.change(description, {
      target: { value: 'Opis' },
    })

    expect(document.getElementById('course-code-hint')?.textContent)
      .toContain('(8/32)')

    expect(document.getElementById('course-name-hint')?.textContent)
      .toContain('(9/200)')

    expect(document.getElementById('course-description-hint')?.textContent)
      .toContain('(4/4000)')
  })

  it('submits normalized valid course data', () => {
    const {
      code,
      name,
      description,
      save,
      onSave,
    } = renderForm()

    fireEvent.change(code, {
      target: { value: '  oib-2026  ' },
    })

    fireEvent.change(name, {
      target: { value: '  Novi kurs  ' },
    })

    fireEvent.change(description, {
      target: { value: '   ' },
    })

    fireEvent.click(save)

    expect(onSave).toHaveBeenCalledTimes(1)

    expect(onSave).toHaveBeenCalledWith({
      code: 'OIB-2026',
      name: 'Novi kurs',
      description: null,
    })

    expect(screen.queryByRole('alert')).toBeNull()
  })

  it('disables form controls while saving', () => {
    const {
      code,
      name,
      description,
      save,
      cancel,
      onSave,
      onCancel,
    } = renderForm(true)

    expect((code as HTMLInputElement).disabled).toBe(true)
    expect((name as HTMLInputElement).disabled).toBe(true)

    expect((description as HTMLTextAreaElement).disabled)
      .toBe(true)

    expect((save as HTMLButtonElement).disabled).toBe(true)
    expect((cancel as HTMLButtonElement).disabled).toBe(true)

    fireEvent.click(save)
    fireEvent.click(cancel)
    fireEvent.submit(code.closest('form')!)

    expect(onSave).not.toHaveBeenCalled()
    expect(onCancel).not.toHaveBeenCalled()
  })

  it('cancels the form without saving a course', () => {
    const { cancel, onSave, onCancel } = renderForm()

    fireEvent.click(cancel)

    expect(onCancel).toHaveBeenCalledTimes(1)
    expect(onSave).not.toHaveBeenCalled()
  })
})
