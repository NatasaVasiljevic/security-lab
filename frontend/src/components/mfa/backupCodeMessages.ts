export const BACKUP_CODE_MESSAGES = {
    rejected: 'The request was not accepted. Check your password and try again.',
    unauthenticated: 'Your session has expired. Sign in again.',
    invalid_code: 'The backup code was not accepted. Use an unused backup code.',
    session_expired: 'Your session has expired. Start sign-in again.',
    csrf: 'Security check failed. Refresh the page and try again.',
    forbidden: 'This operation is not permitted.',
    rate_limited: 'Too many attempts. Wait before trying again.',
    unavailable: 'Backup code services are temporarily unavailable.',
    error: 'The operation could not be completed. Please try again.',
} as const