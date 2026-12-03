
import { useEffect, useRef } from 'react'
import type { KeyboardEvent } from 'react'

type Props = {
  courseName: string
  busy: boolean
  onCancel: () => void
  onConfirm: () => void
}

export default function ArchiveCourseDialog({
  courseName,
  busy,
  onCancel,
  onConfirm,
}: Props) {
  const dialogRef = useRef<HTMLDivElement>(null)
  const cancelRef = useRef<HTMLButtonElement>(null)
  const confirmRef = useRef<HTMLButtonElement>(null)

  useEffect(() => {
    const previous = document.activeElement

    cancelRef.current?.focus()

    return () => {
      if (
        previous instanceof HTMLElement &&
        previous.isConnected &&
        !previous.matches(':disabled')
      ) {
        previous.focus()
      }
    }
  }, [])

  useEffect(() => {
    if (busy) {
      dialogRef.current?.focus()
    } else if (document.activeElement === dialogRef.current) {
      cancelRef.current?.focus()
    }
  }, [busy])

  function handleKeyDown(event: KeyboardEvent<HTMLDivElement>) {
    if (event.key === 'Escape') {
      event.preventDefault()
      event.stopPropagation()

      if (!busy) {
        onCancel()
      }

      return
    }

    if (event.key !== 'Tab') return

    event.preventDefault()

    if (busy) {
      dialogRef.current?.focus()
      return
    }

    const cancel = cancelRef.current
    const confirm = confirmRef.current

    if (event.shiftKey) {
      if (document.activeElement === confirm) {
        cancel?.focus()
      } else {
        confirm?.focus()
      }
    } else {
      if (document.activeElement === cancel) {
        confirm?.focus()
      } else {
        cancel?.focus()
      }
    }
  }

  return (
    <div className="modal-overlay">
      <div
        ref={dialogRef}
        className="archive-modal"
        role="dialog"
        aria-modal="true"
        aria-labelledby="archive-title"
        aria-describedby="archive-warning"
        tabIndex={-1}
        onKeyDown={handleKeyDown}
      >
        <h2 id="archive-title">Arhiviranje kursa</h2>

        <p>
          Da li želite da arhivirate kurs <strong>{courseName}</strong>?
        </p>

        <p id="archive-warning" className="archive-warning">
          Kurs ostaje sačuvan u bazi. Novi upisi neće biti dozvoljeni.
        </p>

        <div className="form-actions">
          <button
            ref={cancelRef}
            type="button"
            className="secondary-button"
            disabled={busy}
            onClick={onCancel}
          >
            Otkaži
          </button>

          <button
            ref={confirmRef}
            type="button"
            className="confirm-archive-button"
            disabled={busy}
            onClick={onConfirm}
          >
            {busy ? 'Arhiviranje…' : 'Potvrdi arhiviranje'}
          </button>
        </div>
      </div>
    </div>
  )
}
