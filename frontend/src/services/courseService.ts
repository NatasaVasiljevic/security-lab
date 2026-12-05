import { listCourses as loadCourses } from '../api/courses'
import type { Team21Result } from '../api/team21Http'
import { apiFetch } from '../auth/apiClient'
import type { Course } from '../types/course'

function listCourses(): Promise<Team21Result<Course[]>> {
  return loadCourses(apiFetch)
}

export const courseService = { listCourses }
