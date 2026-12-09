# Contributing

TriageHub is a clinical decision-support tool. These rules keep it safe and reviewable.

## Safety
- **Clinical rules fail safe.** A missing or unexpected input never makes a result less urgent. A missing vital returns "incomplete", never a false Green.
- A person may lower a proposed zone only with a recorded reason. Software (including any AI feature) never sets or lowers a zone.
- Patient data is synthetic. Never add real names, phone numbers or hospital IDs. No identifiers in logs.

## Workflow
- Tests first for logic (rules, isolation, sync, parsing). Every test owns its data: unique ids, no shared fixed rows.
- One pull request per change, about 400 changed lines of production code. Fill in the pull request template.
- A change is done when CI is green: build, format, unit, integration, architecture tests, secret scan and image build (`docker compose build`).
- List every real problem hit in the pull request under "Problems hit": symptom, cause, fix, how to prevent it.
- Decisions live in `docs/adr/`. Never silently diverge from an ADR; propose a new one.
- Use the domain terms in `CONTEXT.md` (`Arrival`, `Triage`, `Zone`, `Disposition`, `RuleVersion`).
- Test-only credentials go in `.gitleaksignore` by fingerprint, with a comment. Never commit real secrets.

## Local setup
See `README.md` and `deploy/demo/README.md`.
