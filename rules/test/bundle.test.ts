import { describe, expect, it } from 'vitest';
import { read, sha256 } from './support';

// ADR 0015 B1 / S24: the browser's json-logic-js and the copy .NET embeds are the same bytes.
describe('json-logic-js bundle', () => {
  const pinned = read('vendor/SHA256SUMS').split(/\s+/)[0];

  it('the vendored copy matches its pinned SHA-256', () => expect(sha256('vendor/json-logic.js')).toBe(pinned));
  it('the npm package the browser loads is byte-identical to it', () => expect(sha256('node_modules/json-logic-js/logic.js')).toBe(pinned));
});
