import { useState } from 'react'
import type { FormEvent } from 'react'
import { MAX_TITLE_LENGTH, renameLab } from '../../api/labs'
import type { TestUser } from '../../api/labs'
import { failureLines, requestIdOf, statusOf } from './messages'
import ResultMessage from './ResultMessage'
import type { ResultState } from './ResultMessage'
import SignInPrompt from './SignInPrompt'

interface Props {
  /** LAB-01 rute u razvoju još čitaju test identitet; menja se pravom sesijom kad se LAB rute povežu sa IDN. */
  user: TestUser
}

// LAB-01: nastavnik autor menja naslov laboratorije. Forma samo pomaže korisniku;
// pravo i ispravnost naslova proverava server, a ID laboratorije se ne menja.
export default function RenameLabForm({ user }: Props) {
  const [labId, setLabId] = useState('')
  const [title, setTitle] = useState('')
  const [submitting, setSubmitting] = useState(false)
  const [result, setResult] = useState<ResultState | null>(null)
  const [invalidField, setInvalidField] = useState<'id' | 'title' | null>(null)

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()

    if (labId.trim().length === 0) {
      setInvalidField('id')
      setResult({ tone: 'error', lines: ['Unesite ID laboratorije.'] })
      return
    }
    if (title.trim().length === 0) {
      setInvalidField('title')
      setResult({ tone: 'error', lines: ['Unesite novi naslov.'] })
      return
    }

    setInvalidField(null)
    setSubmitting(true)
    setResult(null)
    const outcome = await renameLab(labId.trim(), title, user)
    setSubmitting(false)

    if (outcome.kind === 'renamed') {
      setTitle('')
      setResult({
        tone: 'ok',
        status: 200,
        lines: [`Naslov je promenjen u „${outcome.title}”.`, `ID laboratorije je ostao isti: ${outcome.id}`],
      })
      return
    }
    setInvalidField(outcome.kind === 'invalid' ? 'title' : null)
    setResult({ tone: 'error', lines: failureLines(outcome), status: statusOf(outcome), requestId: requestIdOf(outcome) })
  }

  return (
    <form className="labs-form" onSubmit={handleSubmit} noValidate aria-busy={submitting} aria-labelledby="labs-rename-heading">
      <div className="labs-panel-head">
        <h3 id="labs-rename-heading">Promena naslova</h3>
        <span className="labs-tag">LAB-01</span>
      </div>
      <p className="hint">Samo nastavnik koji je napravio laboratoriju. ID se ne menja.</p>

      <div className="labs-field">
        <label htmlFor="labs-rename-id">ID laboratorije</label>
        <input
          id="labs-rename-id"
          type="text"
          value={labId}
          maxLength={64}
          spellCheck={false}
          autoComplete="off"
          onChange={e => setLabId(e.target.value)}
          aria-invalid={invalidField === 'id'}
          required
        />
      </div>

      <div className="labs-field">
        <label htmlFor="labs-rename-title">Novi naslov</label>
        <input
          id="labs-rename-title"
          type="text"
          value={title}
          maxLength={MAX_TITLE_LENGTH}
          onChange={e => setTitle(e.target.value)}
          aria-describedby="labs-rename-title-hint"
          aria-invalid={invalidField === 'title'}
          required
        />
        <p id="labs-rename-title-hint" className="hint labs-counter">
          Obavezno, najviše {MAX_TITLE_LENGTH} znakova ({title.length}/{MAX_TITLE_LENGTH}).
        </p>
      </div>

      <button type="submit" disabled={submitting}>{submitting ? 'Čuvanje…' : 'Promeni naslov'}</button>
      {result && <ResultMessage {...result} />}
      {result?.status === 401 && <SignInPrompt />}
    </form>
  )
}
