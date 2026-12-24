# Supply chain and header hygiene

What we do so that a known hole in a library, a base image or a header does not reach the demo unnoticed.

## What each job does

| Job | File | Looks at | Catches |
|---|---|---|---|
| Dependabot updates | `.github/dependabot.yml` | NuGet (`Directory.Packages.props`), npm (`web`, `rules`, `design`, `tests/slip`), Docker base images (5 Dockerfiles) and `compose.yaml` images, GitHub Actions | Out-of-date packages. Weekly, minor and patch grouped, 1 to 3 open PRs per ecosystem. |
| Dependabot alerts and security updates | repo Settings | Every dependency the manifests name | A package with a published advisory. Opens a PR at once, ignoring the schedule. |
| `dotnet list package --vulnerable`, `npm audit --audit-level=high` | `.github/workflows/ci.yml` (`dotnet`, `web`, `design`; `checks` needs them all) | Resolved packages | High or Critical advisory: the build fails. |
| CodeQL | `.github/workflows/codeql.yml` | Our own C# and JavaScript/TypeScript source | Bugs in our code: injection, unsafe deserialisation, path traversal. Push to main, PRs, weekly. |
| Trivy image scan | `.github/workflows/supply-chain.yml` (`image-scan`) | The built hosted image (OS packages, .NET runtime, node modules) | CVEs in what we ship, including the base image. Fails on CRITICAL with a fix available. HIGH and unfixed items go to the report only. |
| SBOM | `.github/workflows/supply-chain.yml` (`sbom`) | .NET solution and the web app | Nothing by itself. It is the parts list (CycloneDX JSON), kept as the `sbom` artefact, so "are we affected by package X?" is a search, not an investigation. |
| Gitleaks | `ci.yml` | Commits | Committed secrets. |
| ZAP baseline | `ci.yml` (`compose`), `.zap/rules.tsv` | The running stack | Missing headers. Headers rules are FAIL there. |

## What blocks a merge

- Build, format, tests, `npm audit` High+, `dotnet list package --vulnerable` High+, gitleaks, ZAP FAIL rules, compose and hosted image builds: **required** (`ci` workflow).
- CodeQL and the Trivy gate run on every PR. They run on PRs but are not in the ruleset's required checks, on purpose: `supply-chain` is path-filtered, and a required check that a path filter skips stays Pending and would block docs-only PRs. A red result is still visible on the PR; fix it before merge.
- Trivy is path-filtered on PRs (deploy, src, web, package versions). The weekly run covers an unchanged image.

## Patching a library with a known hole

1. GitHub raises a Dependabot alert and opens a security-update PR for the fixed version.
2. CI runs the full suite on that PR. A passing suite is the evidence the bump is safe.
3. Merge it (`gh pr merge <n> --squash --auto`). Render rebuilds the demo from `main`.
4. If no fixed version exists: pin or exclude the vulnerable code path, record it in an ADR or the PR, and re-check weekly (the Monday scans do this).
5. Transitive packages: the fix is a version bump in `Directory.Packages.props` or an npm `overrides` entry, with a test that still passes.

**Overrides in force** (each hides later pins from npm, so remove it when its line says so):
- `web`: `vite` 8.3.8 (GHSA-p4f5-76q4-ffq7) and `semver` 7.8.6 (GHSA-rfgr-cjwv-66j6), because `@angular/build` 22.2.x pins the vulnerable versions exactly. Remove both when `@angular/build` and `@angular/cli` move to 22.3.1 or later.

Regular (non-security) Dependabot PRs follow the same path. Minor and patch updates are grouped to keep the count low. Major updates arrive alone and get a human read.

## Worm-style npm attacks

A takeover of a maintainer account pushes a malicious version that runs code at `npm install` (post-install scripts). What limits this here: lockfiles are committed and CI uses `npm ci` (exact versions, hashes); Dependabot PRs are reviewed, not applied blindly; the SBOM job installs with `--ignore-scripts`; `npm audit` fails on High advisories; the hosted image installs in a throwaway build stage and ships only the compiled output.

## Headers

Set by `deploy/web/nginx.conf` (compose) and `deploy/hosted/nginx.conf` (Render), the same in both and in the token-slip location (an `add_header` in a location replaces the server's):

- `Strict-Transport-Security: max-age=31536000; includeSubDomains`. Tells browsers to use HTTPS only. Browsers ignore it over plain http (local compose), so it is safe there. No `preload`: that is a hard-to-undo commitment.
- `Permissions-Policy: camera=(), microphone=(), geolocation=(), payment=(), usb=()`. The app uses none of these today. Widen the microphone to `(self)` when voice entry is built.
- `Cross-Origin-Opener-Policy` and `Cross-Origin-Resource-Policy: same-origin`. Isolates the page from other sites (clears ZAP 90004).
- Existing: CSP `frame-ancestors`, `nosniff`, `Referrer-Policy: no-referrer` (the full CSP is a meta tag, `web/docs/csp.md`).

Checked by `deploy/hosted/smoke.sh` (hosted) and the "Web app served with its CSP" step in `ci.yml` (compose). ZAP rules 10063 and 90004 are FAIL in `.zap/rules.tsv`; the other WARNs are listed there with reasons.

## When the repository goes private (Tue 15 Dec)

- **Dependabot alerts, security updates and version updates stay free** on private repos.
- **CodeQL (code scanning) needs GitHub Advanced Security** on a private repo: paid. The `codeql` workflow will fail or be refused. Options: disable the workflow, or run it again when the repo is public. The last public result is the record.
- **Trivy SARIF upload** to the Security tab also needs code scanning. The upload step is `continue-on-error`, and the SARIF is still kept as a workflow artefact. The Trivy gate itself needs nothing from GitHub and keeps working.
- Dependency graph and SBOM artefacts keep working. Secret scanning push protection also needs Advanced Security on private repos; gitleaks in CI does not.
- Private-repo Actions minutes are limited on the free plan. The weekly schedules and the second image build count.
