/** Fixed texts of the MFA screen. No server text is ever shown. */
export const MFA_MESSAGES = {
  incomplete: 'Enter all 6 digits of the code.',
  invalidCode: 'The code was not accepted. Enter the current code from your app. '
    + 'A setup expires after 10 minutes; if yours is older, start again.',
  enabled: 'Two-factor authentication is now enabled. You will be asked for a code the next time you log in.',
  alreadyEnabled: 'Two-factor authentication is already enabled for your account.',
  pending: 'A setup was started recently and its key cannot be shown again. If you already added it to your app, '
    + 'enter the code below. Otherwise wait up to 10 minutes and start again.',
  stillValid: 'The current setup is still valid. Use the key shown above, or wait until it expires (10 minutes).',
  forbidden: 'You are not allowed to set up two-factor authentication.',
  unavailable: 'Two-factor authentication is temporarily unavailable. Please try again later.',
  error: 'Something went wrong. Check your connection and try again.',
} as const