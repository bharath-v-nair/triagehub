# TriageHub

Emergency-department triage for a seven-site trial at Kerala government medical colleges, built on Kerala G.O.(Rt) 998/2020 (Red / Yellow / Green / Black). Offline-first tablets, live zone board, waiting-room display, trial and research dashboards. All data is synthetic.

Stack: .NET 10 (modular monolith) · Angular 22 PWA · PostgreSQL 18 (row-level security per site).

Start here: `docs/brief.md` → `docs/hld.md` → `docs/adr/`. Build plan: `build plan (not published)`.

## Run it locally
Needs Docker and the .NET 10 SDK.

- Whole stack: `docker compose up --build`, then open http://localhost:8080 (`/health/live`, `/health/ready`). Compose creates the database roles, runs the migration bundles and loads the synthetic seed before the API starts; after changing `deploy/db/init`, reset with `docker compose down -v`. Step by step, phone included: "Run the whole stack" below.
- New migration (per module): `dotnet tool restore`, then `dotnet ef migrations add <Name> --project src/Modules/<Module> --startup-project src/TriageHub.Api --context <Module>DbContext --output-dir Internal/Migrations`; make the class `internal`, and call `EnableSiteIsolation` for every table with a `site_id` (the policy-coverage test fails otherwise). Add a new module context to `deploy/migrate/Dockerfile`.
- Tests: `dotnet test --verbosity quiet` (integration tests start `postgres:18` with Testcontainers, so Docker must be running).

## Run the whole stack (laptop and phone)
Works on Intel and Apple-silicon Macs and on Linux: the images build for the machine's own CPU. Needs Docker Desktop running and about 6 GB free disk.

1. From a clean state (deletes the local database):
   `docker compose down -v`
2. Build and start, waiting until everything is healthy (the first build takes about 8 minutes):
   `docker compose up -d --build --wait`
3. Check: `curl http://localhost:8080/health/ready` prints `Healthy`. `docker compose ps -a` shows `migrate` and `seed` as `Exited (0)` and `api`, `web` as `healthy`.
4. Laptop: open http://localhost:8080.
5. Phone on the same Wi-Fi: find the Mac's address with `ipconfig getifaddr en0` (e.g. `192.168.1.4`; if empty, try `en1`, or System Settings → Wi-Fi → Details → IP address), then open `http://<that address>:8080` on the phone. If it does not load, allow incoming connections for Docker in System Settings → Network → Firewall.
6. Stop: `docker compose down` (keeps the data) or `docker compose down -v` (deletes it).

Only the web port (8080) listens on the network; the database stays on `127.0.0.1:5432`. Everything served is synthetic, but anyone on the same Wi-Fi can open it: use a trusted home network and run `docker compose down` when finished.

Signing in: the seed (`deploy/db/seed/dev-seed.sql`) creates sites, staff, roles and devices but no passwords, so there is no ready-made test login yet; a fresh browser is also not an enrolled device. Session cookies are `__Host-` (HTTPS only), so the phone over plain `http://` can load and show the screens but cannot keep a signed-in session; On the laptop use Chrome or Firefox, which treat `http://localhost` as secure; Safari does not.

