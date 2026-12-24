/** Offline PIN check (ADR 0009): salted PBKDF2-SHA-256 through WebCrypto. Only staff who signed in online this shift have one. */
export interface PinRecord {
  salt: string;
  hash: string;
  iterations: number;
  failures: number;
}

export const MAX_PIN_FAILURES = 5;
/** OWASP ASVS 5.0, appendix C, for HMAC-SHA-256. A record holds its own number, so an older one still checks. */
const ITERATIONS = 600_000;

const b64 = (bytes: ArrayBuffer | Uint8Array) =>
  btoa(String.fromCharCode(...new Uint8Array(bytes)));

async function derive(pin: string, salt: string, iterations: number): Promise<string> {
  const key = await crypto.subtle.importKey('raw', new TextEncoder().encode(pin), 'PBKDF2', false, [
    'deriveBits',
  ]);
  const saltBytes = Uint8Array.from(atob(salt), (c) => c.charCodeAt(0));
  const bits = await crypto.subtle.deriveBits(
    { name: 'PBKDF2', hash: 'SHA-256', salt: saltBytes, iterations },
    key,
    256,
  );
  return b64(bits);
}

export async function hashPin(pin: string, iterations = ITERATIONS): Promise<PinRecord> {
  const salt = b64(crypto.getRandomValues(new Uint8Array(16)));
  return { salt, hash: await derive(pin, salt, iterations), iterations, failures: 0 };
}

export async function pinMatches(pin: string, record: PinRecord): Promise<boolean> {
  return (await derive(pin, record.salt, record.iterations)) === record.hash;
}
