
import { cleanup, fireEvent, render, screen } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Course } from '../../types/course'
import CourseCard from './CourseCard'

const activeCourse: Course = {
  id: '21000000-0000-0000-0000-000000000001',
  code: 'OIB-2026',
  name: 'Osnove bezbednosti',
  description: 'Opis kursa',
  status: 'Active',
  createdAt: '2026-11-01T00:00:00Z',
  archivedAt: null,
}

const archivedCourse: Course = {
  ...activeCourse,
  status: 'Archived',
  archivedAt: '2026-11-20T00:00:00Z',
}

afterEach(() => {
  cleanup()
})

function renderCard(
  course: Course = activeCourse,
  busy = false,
) {
  const onArchive = vi.fn()
  const onDetails = vi.fn()

  render(
    <CourseCard
      course={course}
      busy={busy}
      onArchive={onArchive}
      onDetails={onDetails}
    />,
  )

  return { onArchive, onDetails }
}

describe('CourseCard', () => {
  it('displays active course information', () => {
    renderCard()

    expect(screen.getByRole('heading', {
      name: 'Osnove bezbednosti',
    })).toBeTruthy()

    expect(screen.getByText('OIB-2026')).toBeTruthy()
    expect(screen.getByText('Opis kursa')).toBeTruthy()
    expect(screen.getByText('Aktivan')).toBeTruthy()
  })

  it('displays a fallback when the description is missing', () => {
    renderCard({
      ...activeCourse,
      description: null,
    })

    expect(screen.getByText('Opis nije unet.')).toBeTruthy()
  })

  it('displays the creation date using a semantic time element', () => {
    renderCard()

    const time = screen
      .getByRole('article')
      .querySelector('time')

    expect(time?.getAttribute('datetime'))
      .toBe(activeCourse.createdAt)
  })

  it('displays both actions for an active course', () => {
    renderCard()

    expect(screen.getByRole('button', {
      name: 'Detalji kursa OIB-2026',
    })).toBeTruthy()

    expect(screen.getByRole('button', {
      name: 'Arhiviraj kurs OIB-2026',
    })).toBeTruthy()
  })

  it('calls the details handler with the correct course id', () => {
    const { onDetails, onArchive } = renderCard()

    fireEvent.click(screen.getByRole('button', {
      name: 'Detalji kursa OIB-2026',
    }))

    expect(onDetails).toHaveBeenCalledTimes(1)
    expect(onDetails).toHaveBeenCalledWith(activeCourse.id)
    expect(onArchive).not.toHaveBeenCalled()
  })

  it('calls the archive handler with the correct course id', () => {
    const { onArchive, onDetails } = renderCard()

    fireEvent.click(screen.getByRole('button', {
      name: 'Arhiviraj kurs OIB-2026',
    }))

    expect(onArchive).toHaveBeenCalledTimes(1)
    expect(onArchive).toHaveBeenCalledWith(activeCourse.id)
    expect(onDetails).not.toHaveBeenCalled()
  })

  it('displays the archived status and archive information', () => {
    renderCard(archivedCourse)

    expect(screen.getByText('Arhiviran')).toBeTruthy()

    expect(screen.getByText(
      /Istorija kursa je sačuvana/,
    )).toBeTruthy()

    expect(screen.getByText(
      /Novi upisi nisu dozvoljeni/,
    )).toBeTruthy()

    expect(
      screen.getByRole('article')
        .classList.contains('is-archived'),
    ).toBe(true)
  })

  it('does not offer archival for an already archived course', () => {
    renderCard(archivedCourse)

    expect(screen.queryByRole('button', {
      name: 'Arhiviraj kurs OIB-2026',
    })).toBeNull()

    expect(screen.getByRole('button', {
      name: 'Detalji kursa OIB-2026',
    })).toBeTruthy()
  })

  it('displays the archive date returned by the server', () => {
    renderCard(archivedCourse)

    const dates = screen
      .getByRole('article')
      .querySelectorAll('time')

    expect(dates).toHaveLength(2)

    expect(dates[0].getAttribute('datetime'))
      .toBe(archivedCourse.createdAt)

    expect(dates[1].getAttribute('datetime'))
      .toBe(archivedCourse.archivedAt)

    expect(screen.getByText(
      /Datum arhiviranja:/,
    )).toBeTruthy()
  })

  it('does not invent an archive date when it is missing', () => {
    renderCard({
      ...archivedCourse,
      archivedAt: null,
    })

    expect(screen.queryByText(
      /Datum arhiviranja:/,
    )).toBeNull()

    expect(
      screen.getByRole('article')
        .querySelectorAll('time'),
    ).toHaveLength(1)
  })

  it('does not show an archive date for an active course', () => {
    renderCard()

    expect(screen.queryByText(
      /Datum arhiviranja:/,
    )).toBeNull()

    expect(screen.queryByText(
      /Novi upisi nisu dozvoljeni/,
    )).toBeNull()
  })

  it('disables actions while an operation is in progress', () => {
    const { onArchive, onDetails } =
      renderCard(activeCourse, true)

    const details = screen.getByRole('button', {
      name: 'Detalji kursa OIB-2026',
    }) as HTMLButtonElement

    const archive = screen.getByRole('button', {
      name: 'Arhiviraj kurs OIB-2026',
    }) as HTMLButtonElement

    expect(details.disabled).toBe(true)
    expect(archive.disabled).toBe(true)

    fireEvent.click(details)
    fireEvent.click(archive)

    expect(onDetails).not.toHaveBeenCalled()
    expect(onArchive).not.toHaveBeenCalled()
  })
})
