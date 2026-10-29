/** What a failed shift sign-in tells the user. A failure never says which part was wrong (API: POST /session). */
export type SignInProblem = 'not-recognised' | 'too-many' | 'not-responding';

export function signInProblem(status: number): SignInProblem {
  if (status === 429) return 'too-many';
  if (status === 400 || status === 401 || status === 403) return 'not-recognised';
  return 'not-responding';
}
