# Content Security Policy (review N3)

Step 1.7, 29 Oct 2026. Proposed for promotion to an ADR.

## Policy

Set as a `<meta http-equiv>` in `src/index.html`, so it travels with the HTML wherever it is served: nginx on the Mac and at KSDC, Cloudflare Pages on the hosted demo, and the service worker's offline copy.

```
default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:;
font-src 'self'; connect-src 'self'; worker-src 'self'; manifest-src 'self'; object-src 'none';
base-uri 'self'; form-action 'self'
```

nginx adds `frame-ancestors 'none'` as a header (a meta tag can't carry it), plus `X-Content-Type-Options` and `Referrer-Policy`.

## Scripts: `'self'` only, no `autoCsp`, no nonce

- The production build emits no inline script: one `<script src type="module">`. Critical-CSS inlining is off (`inlineCritical: false`), because it adds an inline `onload` handler.
- Angular's `autoCsp` exists for builds that do need inline loader scripts; it hashes them and adds `'strict-dynamic'`. With nothing inline, `'self'` is stricter and simpler.
- A per-request nonce needs a server to rewrite `index.html` on every response. The service worker caches `index.html` and checks its hash against `ngsw.json`, so a rewritten file fails that check, and offline it would replay one nonce anyway.
- `scripts/check-csp.mjs` runs after every build and fails it on an inline script, an inline event handler, a `style` attribute, or `'unsafe-inline'`, `'unsafe-eval'`, `data:`, `blob:` or `*` in `script-src`. The compose CI job checks that the served page carries the policy.

## Styles: `'unsafe-inline'` allowed

- Angular injects component styles as `<style>` elements at run time. Without a nonce (see above), only `'unsafe-inline'` allows them.
- AG Grid (themes injected as `<style>` elements) and ECharts (inline `style` on its tooltip and SVG nodes) need the same. AG Grid's `styleNonce` would only help with a per-request nonce.
- The risk accepted is CSS injection (for example data theft through attribute selectors). The app renders no user-supplied HTML, Angular sanitises bindings, and `script-src` stays strict, so injected CSS can't run code.

## Not yet

- Trusted Types (`require-trusted-types-for 'script'`): Angular supports it, but AG Grid's support is unverified (N3). Try it in step 1.9 with the grid on the page.
- Hosted demo: the Pages Function that proxies `/api` should add the same `frame-ancestors` header.
