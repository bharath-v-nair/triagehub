import { HttpErrorResponse } from '@angular/common/http';

export const UNREACHABLE = 'The server did not answer. Check the connection and try again.';

/** The sentence for a failed request: the server's own when it refused or the feature is off, else ours. */
export function failureText(err: unknown, signedOut = 'Sign in again to go on.'): string {
  const { status, error } = err instanceof HttpErrorResponse ? err : { status: 0, error: null };
  if (status === 401 || error?.code === 'csrf') return signedOut;
  const own = (status >= 400 && status < 500) || error?.code === 'not_available';
  return own && typeof error?.title === 'string' ? error.title : UNREACHABLE;
}
