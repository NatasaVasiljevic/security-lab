/** Fixed texts of the MFA screen. No server text is ever shown. */
export const MFA_MESSAGES = {
  missingPassword: 'Enter your current password.',
  wrongPassword: 'The password was not accepted. After several wrong attempts the account is locked for a while.',
  incomplete: 'Enter all 6 digits of the code.',
  invalidCode: 'The code was not accepted. Enter the current code from your app. '
    + 'If it keeps failing, or the setup is older than 10 minutes, start again: '
    + 'this also shows whether two-factor authentication is already enabled.',
  requiredInvalidCode: 'The code was not accepted. Enter a current 6-digit code. If it keeps failing or setup is older than 10 minutes, use "Start sign-in again" to get a new setup key.',
  enabled: 'Two-factor authentication is now enabled. You will be asked for a code the next time you log in.',
  alreadyEnabled: 'Two-factor authentication is already enabled for your account.',
  pending: 'A setup was started recently and its key cannot be shown again. If you already added it to your app, '
    + 'enter the code below. Otherwise wait up to 10 minutes and start again.',
  stillValid: 'The current setup is still valid. Use the key shown above, or wait until it expires (10 minutes).',
  stillPending: 'The previous setup is still in progress, so a new one cannot be started yet. '
    + 'Enter the code from your app, or try again in a few minutes.',
  requiredPending: 'A previous enrollment is still pending and its key cannot be shown again. If you already added the key to your authenticator app, enter the current code below. Otherwise use "Start sign-in again" to try again, or wait up to 10 minutes for the pending setup to expire.',
  verificationAfterEnrollment: 'The code used to confirm setup has already been used. Wait for the next 30-second code before finishing sign-in.',
  csrf: 'Security check failed. Refresh the page and try again.',
  forbidden: 'You are not allowed to set up two-factor authentication.',
  unavailable: 'Two-factor authentication is temporarily unavailable. Please try again later.',
  error: 'Something went wrong. Check your connection and try again.',
} as const