import { useState } from 'react'
import type { FormEvent } from 'react'
import { addTranslation, TRANSLATION_LIMITS } from '../../api/labTranslations'
import { failureLines, requestIdOf, statusOf } from './messages'
import ResultMessage from './ResultMessage'
import type { ResultState } from './ResultMessage'
import SignInPrompt from './SignInPrompt'

type Field = 'labId' | 'revisionId' | 'title'

const EMPTY = { labId: '', revisionId: '', title: '', description: '', instructions: '' }

// LAB-07: nastavnik autor dodaje engleski prevod NACRTU revizije. Srpski tekst je deo same revizije,
// pa se ovde ne unosi. Identitet je prava sesija; pravo i ograničenja proverava server.
export default function TranslationForm() {
  const [values, setValues] = useState(EMPTY)
  const [submitting, setSubmitting] = useState(false)
  const [result, setResult] = useState<ResultState | null>(null)
  const [invalidField, setInvalidField] = useState<Field | null>(null)

  function update(field: keyof typeof EMPTY, value: string) {
    setValues(current => ({ ...current, [field]: value }))
  }

  function firstMissing(): Field | null {
    if (values.labId.trim().length === 0) return 'labId'
    if (values.revisionId.trim().length === 0) return 'revisionId'
    if (values.title.trim().length === 0) return 'title'
    return null
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()

    const missing = firstMissing()
    if (missing) {
      setInvalidField(missing)
      setResult({ tone: 'error', lines: ['Popunite ID laboratorije, ID revizije i naslov prevoda.'] })
      return
    }

    setInvalidField(null)
    setSubmitting(true)
    setResult(null)
    const outcome = await addTranslation(values.labId.trim(), values.revisionId.trim(), {
      title: values.title,
      description: values.description,
      instructions: values.instructions,
    })
    setSubmitting(false)

    if (outcome.kind === 'added') {
      setValues(current => ({ ...current, title: '', description: '', instructions: '' }))
      setResult({
        tone: 'ok',
        status: 201,
        lines: ['Engleski prevod je dodat nacrtu revizije.', 'Biće vidljiv studentima kad revizija bude objavljena.'],
      })
      return
    }
    if (outcome.kind === 'notDraft') {
      setResult({ tone: 'error', status: 409, lines: ['Prevod se može dodati samo nacrtu revizije, ne objavljenoj.'] })
      return
    }
    setInvalidField(outcome.kind === 'invalid' ? 'title' : null)
    setResult({ tone: 'error', lines: failureLines(outcome), status: statusOf(outcome), requestId: requestIdOf(outcome) })
  }

  return (
    <form className="labs-form" onSubmit={handleSubmit} noValidate aria-busy={submitting} aria-labelledby="labs-translation-heading">
      <div className="labs-panel-head">
        <h3 id="labs-translation-heading">Engleski prevod</h3>
        <span className="labs-tag">LAB-07</span>
      </div>
      <p className="hint">Samo nastavnik koji je napravio laboratoriju, i samo za nacrt revizije. Revizija i ocenjivanje se ne menjaju.</p>

      <div className="labs-field">
        <label htmlFor="labs-tr-lab">ID laboratorije</label>
        <input id="labs-tr-lab" type="text" value={values.labId} maxLength={64} spellCheck={false} autoComplete="off"
          onChange={e => update('labId', e.target.value)} aria-invalid={invalidField === 'labId'} required />
      </div>

      <div className="labs-field">
        <label htmlFor="labs-tr-revision">ID revizije (nacrt)</label>
        <input id="labs-tr-revision" type="text" value={values.revisionId} maxLength={64} spellCheck={false} autoComplete="off"
          onChange={e => update('revisionId', e.target.value)} aria-invalid={invalidField === 'revisionId'} required />
      </div>

      <div className="labs-field">
        <label htmlFor="labs-tr-title">Naslov (engleski)</label>
        <input id="labs-tr-title" type="text" lang="en" value={values.title} maxLength={TRANSLATION_LIMITS.title}
          onChange={e => update('title', e.target.value)} aria-describedby="labs-tr-title-hint"
          aria-invalid={invalidField === 'title'} required />
        <p id="labs-tr-title-hint" className="hint labs-counter">
          Obavezno, najviše {TRANSLATION_LIMITS.title} znakova ({values.title.length}/{TRANSLATION_LIMITS.title}).
        </p>
      </div>

      <div className="labs-field">
        <label htmlFor="labs-tr-description">Opis (engleski)</label>
        <textarea id="labs-tr-description" lang="en" rows={3} value={values.description}
          maxLength={TRANSLATION_LIMITS.description} onChange={e => update('description', e.target.value)}
          aria-describedby="labs-tr-description-hint" />
        <p id="labs-tr-description-hint" className="hint labs-counter">
          Najviše {TRANSLATION_LIMITS.description} znakova ({values.description.length}/{TRANSLATION_LIMITS.description}).
        </p>
      </div>

      <div className="labs-field">
        <label htmlFor="labs-tr-instructions">Uputstvo (engleski)</label>
        <textarea id="labs-tr-instructions" lang="en" rows={5} value={values.instructions}
          maxLength={TRANSLATION_LIMITS.instructions} onChange={e => update('instructions', e.target.value)}
          aria-describedby="labs-tr-instructions-hint" />
        <p id="labs-tr-instructions-hint" className="hint labs-counter">
          Najviše {TRANSLATION_LIMITS.instructions} znakova.
        </p>
      </div>

      <button type="submit" disabled={submitting}>{submitting ? 'Slanje…' : 'Dodaj prevod'}</button>
      {result && <ResultMessage {...result} />}
      {result?.status === 401 && <SignInPrompt />}
    </form>
  )
}
