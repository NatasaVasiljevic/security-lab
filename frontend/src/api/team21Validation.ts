/**
 * Runtime checks for Team 21 API answers (ACC-01, ACC-06). A TypeScript type says nothing about what a
 * server actually sent, so every JSON success body is checked against the backend contract before it
 * reaches React state.
 *
 * A validator only answers yes or no: it never throws, converts, fills in or filters anything. Extra
 * properties are ignored, so a compatible server addition does not break the client.
 */
export type Validator<T> = (value: unknown) => value is T

/** A plain JSON object: not null and not an array. */
export const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value)

export const isString = (value: unknown): value is string => typeof value === 'string'

export const isNullableString = (value: unknown): value is string | null =>
  value === null || typeof value === 'string'

/** One of the given string values, nothing else. */
export const oneOf = <T extends string>(...values: readonly T[]) =>
  (value: unknown): value is T => typeof value === 'string' && (values as readonly string[]).includes(value)

/** An array whose every element passes `item`. An empty array is valid; one bad element fails it all. */
export const arrayOf = <T>(item: Validator<T>): Validator<T[]> =>
  (value: unknown): value is T[] => Array.isArray(value) && value.every(element => item(element))
