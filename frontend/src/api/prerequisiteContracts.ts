export type UnlockStatus = {
  isUnlocked: boolean
  missingPrerequisites: string[]
}

export function isUnlockStatus(data: unknown): data is UnlockStatus {
  if (!data || typeof data !== 'object') return false
  const candidate = data as Partial<UnlockStatus>
  if (typeof candidate.isUnlocked !== 'boolean' || !Array.isArray(candidate.missingPrerequisites)) return false
  if (!candidate.missingPrerequisites.every(id => typeof id === 'string' && id.trim().length > 0)) return false
  return candidate.isUnlocked === (candidate.missingPrerequisites.length === 0)
}
