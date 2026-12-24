import { HttpErrorResponse } from '@angular/common/http';

export const UNREACHABLE = 'The server did not answer. Check the connection and try again.';

/** Server errors a person must read: the feature is off, or a frozen file is damaged. */
const OWN_WORDS = new Set<unknown>(['not_available', 'file_changed']);

/** The sentence for a failed request: the server's own when it refused or the feature is off, else ours. */
export function failureText(err: unknown, signedOut = 'Sign in again to go on.'): string {
  const { status, error } = err instanceof HttpErrorResponse ? err : { status: 0, error: null };
  if (status === 401 || error?.code === 'csrf') return signedOut;
  const own = (status >= 400 && status < 500) || OWN_WORDS.has(error?.code);
  return own && typeof error?.title === 'string' ? error.title : UNREACHABLE;
}
