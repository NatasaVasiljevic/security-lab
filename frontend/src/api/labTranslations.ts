// LAB-07: dodavanje engleskog prevoda nacrtu revizije (POST /api/laboratories/{labId}/revisions/{revisionId}/translations).
//
// Ovaj modul radi samo jednu stvar: šalje prevod i vraća ishod. Ne baca izuzetke; svaka greška
// postaje vrednost koju ekran prikazuje (isti obrazac kao u api/labs.ts).
// Identitet je prava sesija (kolačić), bez X-Test-User; pravo (nastavnik autor) proverava server.

import { csrfFetch } from '../auth/csrf'
import { LABS_BASE_PATH, toFailure } from './labs'
import type { ApiFailure } from './labs'

/** Ograničenja iz LAB-07 backenda; ovde su samo pomoć korisniku, server ih proverava sam. */
export const TRANSLATION_LIMITS = { title: 200, description: 2000, instructions: 20000 } as const

/** Prevod se dodaje samo na engleski: srpski tekst je deo same revizije. */
export const TRANSLATION_LANGUAGE = 'en'

export interface TranslationInput {
  title: string
  description: string
  instructions: string
}

export type AddTranslationOutcome =
  | { kind: 'added'; revisionId: string }
  | { kind: 'notDraft' }
  | ApiFailure

const REVISION_NOT_DRAFT = 'REVISION_NOT_DRAFT'

function translationsPath(labId: string, revisionId: string): string {
  return `${LABS_BASE_PATH}/${encodeURIComponent(labId)}/revisions/${encodeURIComponent(revisionId)}/translations`
}

async function readCode(res: Response): Promise<string | null> {
  try {
    const body: unknown = await res.clone().json()
    const code = (body as { code?: unknown } | null)?.code
    return typeof code === 'string' ? code : null
  } catch {
    return null
  }
}

async function readRevisionId(res: Response): Promise<string | null> {
  try {
    const body: unknown = await res.json()
    const revisionId = (body as { revisionId?: unknown } | null)?.revisionId
    return typeof revisionId === 'string' ? revisionId : null
  } catch {
    return null
  }
}

export async function addTranslation(
  labId: string,
  revisionId: string,
  input: TranslationInput,
): Promise<AddTranslationOutcome> {
  let res: Response
  try {
    res = await csrfFetch(translationsPath(labId, revisionId), {
      method: 'POST',
      headers: { Accept: 'application/json', 'Content-Type': 'application/json' },
      credentials: 'same-origin',
      body: JSON.stringify({ language: TRANSLATION_LANGUAGE, ...input }),
    })
  } catch {
    return { kind: 'error' }
  }

  if (res.status === 201) {
    const createdRevisionId = await readRevisionId(res)
    return createdRevisionId ? { kind: 'added', revisionId: createdRevisionId } : { kind: 'error' }
  }
  if (res.status === 409 && (await readCode(res)) === REVISION_NOT_DRAFT) return { kind: 'notDraft' }
  return toFailure(res)
}
