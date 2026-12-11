# Load tests (k6)

Three profiles against a **local** stack. `lib.js` refuses any host except `localhost`, `127.0.0.1` or `host.docker.internal` (the Mac, seen from the k6 container): never point these at the hosted demo.

| File | Question | What it does | Pass rule |
|---|---|---|---|
| `peak.js` | N1, N2 | 25 iterations/s for 5 min (an iteration is 1 request, or 2 for register + triage) (`DURATION=30m` for the full N1 run) | writes p95 < 300 ms, p99 < 800 ms; reads p95 < 500 ms; errors < 1% |
| `stress.js` | N3 | ramps 25 → 600 req/s; stops itself at the first failing second | p95 < 1 s, errors < 1% |
| `spike.js` | N4 | 25 req/s, then 5× (125 req/s) for 2 min, then back | p95 < 1 s, errors < 1% |

A broken threshold makes k6 exit non-zero, so a CI step could gate on it (not wired: runs are minutes long and the numbers depend on the machine).

Traffic mix per request (see `lib.js`): about 12% register + triage (two writes), the rest `GET /board` and `GET /board/attention`. Sign-in uses the Development shortcut `/api/v1/dev/*`, as a nurse on one tablet.

## Run

A second stack, next to your live one (other ports, rate limits raised: they count per device and per staff member, and k6 uses one):

```bash
docker compose -p th-load -f compose.yaml -f tools/load/compose.load.yaml up -d --build --wait web
```

Load a full synthetic day (about 3,500 arrivals across 7 sites; the board then reads real volume):

```bash
dotnet run --project tools/Synthetic -- load --profile demo --connection "Host=127.0.0.1;Port=15432;Database=triagehub;Username=triagehub_system;Password=system-local"
```

Run a profile with k6's Docker image (nothing to install; `host.docker.internal` is the Mac as seen from the container):

```bash
docker run --rm -i -v "$PWD/tools/load:/load" -e BASE_URL=http://host.docker.internal:18080 grafana/k6:latest run /load/peak.js
```

For the 30-minute N1 run add `-e DURATION=30m`. Swap `peak.js` for `stress.js` or `spike.js`. Clean up: `docker compose -p th-load down --rmi local -v`.

Results and the machine they ran on: `docs/nfr.md` § "Measured load results".
