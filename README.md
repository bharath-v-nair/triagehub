# TriageHub

Emergency-department triage for a seven-site trial at Kerala government medical colleges, built on Kerala G.O.(Rt) 998/2020 (Red / Yellow / Green / Black). Offline-first tablets, live zone board, waiting-room display, trial and research dashboards. All data is synthetic.

Stack: .NET 10 (modular monolith) · Angular 22 PWA · PostgreSQL 18 (row-level security per site).

Start here: `docs/brief.md` → `docs/hld.md` → `docs/adr/`. Build plan: `build plan (not published)`.

## Run it locally
Needs Docker and the .NET 10 SDK.

- Whole stack: `docker compose up --build`, then open http://localhost:8080 (`/health/live`, `/health/ready`). Compose creates the database roles, runs the migration bundles and loads the synthetic seed before the API starts; after changing `deploy/db/init`, reset with `docker compose down -v`.
- New migration (per module): `dotnet tool restore`, then `dotnet ef migrations add <Name> --project src/Modules/<Module> --startup-project src/TriageHub.Api --context <Module>DbContext --output-dir Internal/Migrations`; make the class `internal`, and call `EnableSiteIsolation` for every table with a `site_id` (the policy-coverage test fails otherwise). Add a new module context to `deploy/migrate/Dockerfile`.
- Tests: `dotnet test --verbosity quiet` (integration tests start `postgres:18` with Testcontainers, so Docker must be running).
