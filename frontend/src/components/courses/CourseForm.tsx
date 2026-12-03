
import { useEffect, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import type { CreateCourseRequest } from '../../types/course'
import {
  normalizeCourse,
  validateCourse,
} from '../../lib/courseRules'

interface Props {
  onSave: (input: CreateCourseRequest) => Promise<void>
  onCancel: () => void
  busy: boolean
}

type Field = 'code' | 'name' | 'description'

type ValidationError = {
  field: Field
  message: string
}

export default function CourseForm({
  onSave,
  onCancel,
  busy,
}: Props) {
  const [code, setCode] = useState('')
  const [name, setName] = useState('')
  const [description, setDescription] = useState('')
  const [error, setError] = useState<ValidationError | null>(null)

  const codeRef = useRef<HTMLInputElement>(null)
  const nameRef = useRef<HTMLInputElement>(null)
  const descriptionRef = useRef<HTMLTextAreaElement>(null)

  useEffect(() => {
    if (!error) return

    switch (error.field) {
      case 'code':
        codeRef.current?.focus()
        break

      case 'name':
        nameRef.current?.focus()
        break

      case 'description':
        descriptionRef.current?.focus()
        break
    }
  }, [error])

  function getInvalidField(value: CreateCourseRequest): Field {
    if (validateCourse({
      code: value.code,
      name: 'Valid course',
      description: null,
    })) {
      return 'code'
    }

    if (validateCourse({
      code: 'VALID',
      name: value.name,
      description: null,
    })) {
      return 'name'
    }

    return 'description'
  }

  function clearFieldError(field: Field) {
    setError(current =>
      current?.field === field ? null : current,
    )
  }

  function describedBy(field: Field): string {
    const hintId = `course-${field}-hint`

    return error?.field === field
      ? `${hintId} course-form-error`
      : hintId
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()

    if (busy) return

    const value = normalizeCourse({
      code,
      name,
      description,
    })

    const validationError = validateCourse(value)

    if (validationError) {
      setError({
        field: getInvalidField(value),
        message: validationError,
      })

      return
    }

    setError(null)
    await onSave(value)
  }

  return (
    <form className="course-form" onSubmit={submit} noValidate>
      <h3>Kreiranje novog kursa</h3>

      <div className="form-group">
        <label htmlFor="course-code">
          Šifra kursa *
        </label>

        <input
          ref={codeRef}
          id="course-code"
          value={code}
          onChange={(event) => {
            setCode(event.target.value)
            clearFieldError('code')
          }}
          maxLength={33}
          required
          disabled={busy}
          placeholder="Npr. OIB-2026"
          aria-invalid={error?.field === 'code'}
          aria-describedby={describedBy('code')}
        />

        <small id="course-code-hint" className="field-hint">
          Obavezno polje. Najviše 32 karaktera.
          Šifra se pretvara u velika slova.
          ({code.trim().toUpperCase().length}/32)
        </small>
      </div>

      <div className="form-group">
        <label htmlFor="course-name">
          Naziv kursa *
        </label>

        <input
          ref={nameRef}
          id="course-name"
          value={name}
          onChange={(event) => {
            setName(event.target.value)
            clearFieldError('name')
          }}
          maxLength={201}
          required
          disabled={busy}
          placeholder="Naziv kursa"
          aria-invalid={error?.field === 'name'}
          aria-describedby={describedBy('name')}
        />

        <small id="course-name-hint" className="field-hint">
          Obavezno polje. Najviše 200 karaktera.
          ({name.trim().length}/200)
        </small>
      </div>

      <div className="form-group">
        <label htmlFor="course-description">
          Opis kursa (opciono)
        </label>

        <textarea
          ref={descriptionRef}
          id="course-description"
          value={description}
          onChange={(event) => {
            setDescription(event.target.value)
            clearFieldError('description')
          }}
          maxLength={4001}
          rows={4}
          disabled={busy}
          placeholder="Kratak opis kursa"
          aria-invalid={error?.field === 'description'}
          aria-describedby={describedBy('description')}
        />

        <small
          id="course-description-hint"
          className="field-hint"
        >
          Opciono polje. Najviše 4000 karaktera.
          ({description.trim().length}/4000)
        </small>
      </div>

      {error && (
        <p
          id="course-form-error"
          className="form-error"
          role="alert"
        >
          {error.message}
        </p>
      )}

      <div className="form-actions">
        <button
          type="button"
          className="secondary-button"
          onClick={onCancel}
          disabled={busy}
        >
          Otkaži
        </button>

        <button
          type="submit"
          className="primary-button"
          disabled={busy}
        >
          {busy ? 'Čuvanje…' : 'Sačuvaj kurs'}
        </button>
      </div>
    </form>
  )
}
