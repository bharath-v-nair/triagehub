import { signInProblem } from './sign-in-problem';

describe('signInProblem', () => {
  it('never tells a wrong password apart from a wrong user name or PIN', () => {
    expect(signInProblem(400)).toBe('not-recognised');
    expect(signInProblem(401)).toBe('not-recognised');
    expect(signInProblem(403)).toBe('not-recognised');
  });

  it('reports no answer, or a server error, as the service not responding', () => {
    expect(signInProblem(0)).toBe('not-responding');
    expect(signInProblem(500)).toBe('not-responding');
    expect(signInProblem(503)).toBe('not-responding');
  });

  it('reports the rate limit', () => {
    expect(signInProblem(429)).toBe('too-many');
  });
});
