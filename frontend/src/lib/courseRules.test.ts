
import { describe, expect, it } from 'vitest'
import { normalizeCourse, validateCourse } from './courseRules'

describe('validateCourse', () => {
  it('accepts valid course data', () => {
    expect(validateCourse({
      code: 'OIB-2026',
      name: 'Osnove informacione bezbednosti',
      description: 'Opis kursa',
    })).toBeNull()
  })

  it.each(['', '   '])('rejects missing course code: "%s"', (code) => {
    expect(validateCourse({
      code,
      name: 'Novi kurs',
    })).toBe('Šifra kursa je obavezna.')
  })

  it.each(['', '   '])('rejects missing course name: "%s"', (name) => {
    expect(validateCourse({
      code: 'OIB-2026',
      name,
    })).toBe('Naziv kursa je obavezan.')
  })

  it('accepts a course code with exactly 32 characters', () => {
    expect(validateCourse({
      code: 'A'.repeat(32),
      name: 'Novi kurs',
    })).toBeNull()
  })

  it('rejects a course code with 33 characters', () => {
    expect(validateCourse({
      code: 'A'.repeat(33),
      name: 'Novi kurs',
    })).toBe('Šifra kursa može imati najviše 32 karaktera.')
  })

  it('accepts a course name with exactly 200 characters', () => {
    expect(validateCourse({
      code: 'OIB-2026',
      name: 'A'.repeat(200),
    })).toBeNull()
  })

  it('rejects a course name with 201 characters', () => {
    expect(validateCourse({
      code: 'OIB-2026',
      name: 'A'.repeat(201),
    })).toBe('Naziv kursa može imati najviše 200 karaktera.')
  })

  it('accepts a description with exactly 4000 characters', () => {
    expect(validateCourse({
      code: 'OIB-2026',
      name: 'Novi kurs',
      description: 'A'.repeat(4000),
    })).toBeNull()
  })

  it('rejects a description with 4001 characters', () => {
    expect(validateCourse({
      code: 'OIB-2026',
      name: 'Novi kurs',
      description: 'A'.repeat(4001),
    })).toBe('Opis može imati najviše 4000 karaktera.')
  })

  it.each([undefined, null, '', '   '])(
    'accepts an optional description: %s',
    (description) => {
      expect(validateCourse({
        code: 'OIB-2026',
        name: 'Novi kurs',
        description,
      })).toBeNull()
    },
  )

  it('validates field lengths after trimming whitespace', () => {
    expect(validateCourse({
      code: `  ${'A'.repeat(32)}  `,
      name: `  ${'A'.repeat(200)}  `,
      description: `  ${'A'.repeat(4000)}  `,
    })).toBeNull()
  })
})

describe('normalizeCourse', () => {
  it('trims all fields and converts the code to uppercase', () => {
    expect(normalizeCourse({
      code: '  oib-2026  ',
      name: '  Novi kurs  ',
      description: '  Opis kursa  ',
    })).toEqual({
      code: 'OIB-2026',
      name: 'Novi kurs',
      description: 'Opis kursa',
    })
  })

  it.each([undefined, null, '', '   '])(
    'normalizes an empty description to null: %s',
    (description) => {
      expect(normalizeCourse({
        code: 'OIB-2026',
        name: 'Novi kurs',
        description,
      })).toEqual({
        code: 'OIB-2026',
        name: 'Novi kurs',
        description: null,
      })
    },
  )

  it('does not modify the original input', () => {
    const input = {
      code: '  oib-2026  ',
      name: '  Novi kurs  ',
      description: '  Opis kursa  ',
    }

    normalizeCourse(input)

    expect(input).toEqual({
      code: '  oib-2026  ',
      name: '  Novi kurs  ',
      description: '  Opis kursa  ',
    })
  })
})
