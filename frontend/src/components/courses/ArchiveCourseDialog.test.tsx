
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import ArchiveCourseDialog from './ArchiveCourseDialog'

afterEach(() => {
  cleanup()
})

function renderDialog(busy = false) {
  const onCancel = vi.fn()
  const onConfirm = vi.fn()

  const view = render(
    <ArchiveCourseDialog
      courseName="Osnove bezbednosti"
      busy={busy}
      onCancel={onCancel}
      onConfirm={onConfirm}
    />,
  )

  return {
    ...view,
    onCancel,
    onConfirm,
    dialog: screen.getByRole('dialog'),
    cancel: screen.getByRole('button', { name: 'Otkaži' }),
    confirm: screen.getByRole('button', {
      name: busy ? 'Arhiviranje…' : 'Potvrdi arhiviranje',
    }),
  }
}

describe('ArchiveCourseDialog accessibility', () => {
  it('provides an accessible name and description', () => {
    const { dialog } = renderDialog()

    expect(screen.getByRole('dialog', {
      name: 'Arhiviranje kursa',
    })).toBe(dialog)

    expect(dialog.getAttribute('aria-modal')).toBe('true')

    const descriptionId = dialog.getAttribute('aria-describedby')

    expect(descriptionId).toBeTruthy()
    expect(document.getElementById(descriptionId!)?.textContent)
      .toContain('Novi upisi neće biti dozvoljeni.')
  })

  it('focuses the cancel button when opened', () => {
    const { cancel } = renderDialog()

    expect(document.activeElement).toBe(cancel)
  })

  it('moves focus between buttons using Tab', () => {
    const { cancel, confirm } = renderDialog()

    fireEvent.keyDown(cancel, { key: 'Tab' })
    expect(document.activeElement).toBe(confirm)

    fireEvent.keyDown(confirm, { key: 'Tab' })
    expect(document.activeElement).toBe(cancel)
  })

  it('moves focus backwards using Shift and Tab', () => {
    const { cancel, confirm } = renderDialog()

    fireEvent.keyDown(cancel, {
      key: 'Tab',
      shiftKey: true,
    })

    expect(document.activeElement).toBe(confirm)

    fireEvent.keyDown(confirm, {
      key: 'Tab',
      shiftKey: true,
    })

    expect(document.activeElement).toBe(cancel)
  })

  it('cancels the dialog when Escape is pressed', () => {
    const { cancel, onCancel, onConfirm } = renderDialog()

    fireEvent.keyDown(cancel, { key: 'Escape' })

    expect(onCancel).toHaveBeenCalledTimes(1)
    expect(onConfirm).not.toHaveBeenCalled()
  })

  it('cancels when the cancel button is clicked', () => {
    const { cancel, onCancel, onConfirm } = renderDialog()

    fireEvent.click(cancel)

    expect(onCancel).toHaveBeenCalledTimes(1)
    expect(onConfirm).not.toHaveBeenCalled()
  })

  it('confirms only when the confirm button is clicked', () => {
    const { confirm, onCancel, onConfirm } = renderDialog()

    expect(onConfirm).not.toHaveBeenCalled()

    fireEvent.click(confirm)

    expect(onConfirm).toHaveBeenCalledTimes(1)
    expect(onCancel).not.toHaveBeenCalled()
  })

  it('disables both actions while archival is in progress', () => {
    const { cancel, confirm, onCancel, onConfirm } =
      renderDialog(true)

    expect((cancel as HTMLButtonElement).disabled).toBe(true)
    expect((confirm as HTMLButtonElement).disabled).toBe(true)

    fireEvent.click(cancel)
    fireEvent.click(confirm)

    expect(onCancel).not.toHaveBeenCalled()
    expect(onConfirm).not.toHaveBeenCalled()
  })

  it('does not cancel an ongoing operation when Escape is pressed', () => {
    const { dialog, onCancel, onConfirm } = renderDialog(true)

    fireEvent.keyDown(dialog, { key: 'Escape' })

    expect(onCancel).not.toHaveBeenCalled()
    expect(onConfirm).not.toHaveBeenCalled()
  })

  it('keeps focus inside the dialog while archival is in progress', () => {
    const { dialog } = renderDialog(true)

    expect(document.activeElement).toBe(dialog)

    fireEvent.keyDown(dialog, { key: 'Tab' })
    expect(document.activeElement).toBe(dialog)

    fireEvent.keyDown(dialog, {
      key: 'Tab',
      shiftKey: true,
    })

    expect(document.activeElement).toBe(dialog)
  })

  it('restores focus to cancel when the busy state ends', () => {
    const { rerender, dialog, cancel, onCancel, onConfirm } =
      renderDialog()

    rerender(
      <ArchiveCourseDialog
        courseName="Osnove bezbednosti"
        busy={true}
        onCancel={onCancel}
        onConfirm={onConfirm}
      />,
    )

    expect(document.activeElement).toBe(dialog)

    rerender(
      <ArchiveCourseDialog
        courseName="Osnove bezbednosti"
        busy={false}
        onCancel={onCancel}
        onConfirm={onConfirm}
      />,
    )

    expect(document.activeElement).toBe(cancel)
  })
})
