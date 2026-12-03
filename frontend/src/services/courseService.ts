import { listCourses as loadCourses } from '../api/courses'
import { apiFetch } from '../auth/apiClient'
import type { Course } from '../types/course'

// Existing LAB forms consume a promise of courses and handle rejections themselves.
async function listCourses(): Promise<Course[]> {
  const result = await loadCourses(apiFetch)
  return result.ok ? result.data : Promise.reject(new Error(result.error.message))
}

export const courseService = { listCourses }
