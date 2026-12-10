/**
 * ADR 0005 / ADR 0015 B6 classes for a command's response. `status` 0 means no response (network down, API asleep).
 * - done: 2xx, including 200 Idempotent-Replayed for a resend.
 * - conflict: 409; the server stored it as a conflict. Shown to a person, never merged by the client.
 * - auth: 401/403; re-authenticate prompt, then the same command is retried automatically.
 * - retry: no response, 408, 425, 429, 5xx; retried with backoff, same Idempotency-Key.
 * - reject: any other 4xx (400, 404, 415, 422): a malformed request, which is a bug. Kept and shown, never dropped.
 *   Also 403 `pin_required` (ADR 0027 §2): a death that reached the server without the doctor's fresh PIN step. Signing in
 *   again would not fix it, so it must not hold back the queue; it stays visible and the patient stays on the boards as living.
 */
export type ErrorClass = 'done' | 'conflict' | 'auth' | 'retry' | 'reject';

export function classify(status: number, code?: string): ErrorClass {
  if (status >= 200 && status < 300) return 'done';
  if (status === 409) return 'conflict';
  if (status === 403 && code === 'pin_required') return 'reject';
  if (status === 401 || status === 403) return 'auth';
  if (status === 0 || status === 408 || status === 425 || status === 429 || status >= 500)
    return 'retry';
  return 'reject';
}

/** Network retry delays (LLD §3): 1, 2, 5, 15 s, then every 15 s. */
export function backoffMs(failures: number): number {
  const steps = [1_000, 2_000, 5_000, 15_000];
  return steps[Math.min(Math.max(failures, 1), steps.length) - 1];
}
