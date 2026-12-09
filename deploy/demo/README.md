# Demo on one laptop: one window per device

A real emergency department has separate devices: the registration desk, the nurse's tablet, the doctor's workstation and
the TV at the nurses' station. TriageHub knows each device by its browser, so two windows of the same Chrome profile are
the same device, and the demo breaks (this is what went wrong on 10 Nov). `open-ed.sh` opens four Chrome windows that each
have their own Chrome data folder, so each one is its own device, already signed in:

| Window (place on screen) | Device | Signed in as | Opens |
|---|---|---|---|
| **Desk** (top left) | registration desk | DEO | Registration |
| **Nurse** (top right) | tablet | Nurse | Triage |
| **Doctor** (bottom left) | workstation | Doctor | Zone board |
| **Wall** (bottom right) | staff wall board (TV) | nobody (a screen) | Wall board |

Everything is synthetic. The data folders are in `~/Library/Application Support/TriageHub demo/` and never touch your own
Chrome profile.

## Before the meeting (about 15 minutes before)

1. Open **Docker Desktop** and wait until it says "Engine running".
2. Open **Terminal** (press Cmd+Space, type `Terminal`, press Enter) and go to the project folder:
   ```bash
   cd ~/triagehub
   ```
3. Start the stack (the first build takes a few minutes; later starts take seconds):
   ```bash
   docker compose up -d --wait
   ```
4. Start the live synthetic department, in a second Terminal tab (Cmd+T), in the same folder, and leave it running:
   ```bash
   dotnet run --project tools/Synthetic -- live
   ```
   It first fills in the last 12 hours at all seven sites (patients on the board, the wall board and the seven-site overview),
   then keeps patients arriving, being re-triaged, seen and leaving in real time, so the department stays a working one: only
   the odd patient is ever overdue for re-triage. It prints `Live feed: backfilled … now live at all sites`. Ctrl+C stops
   it; starting it again carries on without writing anything twice. To start from a clean department, run
   `docker compose down -v`, then steps 3 and 4 again.
5. (Older one-off load, kept for tests: `load --profile demo` writes the same last 8 hours once, but nobody re-triages those
   patients afterwards, so after about half an hour more of them show "Re-triage … late". Use `live` for a demo.)
6. Open the four windows:
   ```bash
   deploy/demo/open-ed.sh
   ```
   Each window shows "Dev sign-in" for a moment, then its screen. The first time, Chrome may show a welcome page in a window:
   close that tab.

If a screen locks (the padlock screen), tap the name and type the PIN **4821**.

## During the demo

- Click a window to bring it forward; press **Cmd+Ctrl+F** in it for full screen, and again to go back to the grid.
- To show one screen bigger, press **Cmd+Plus** in that window (Cmd+0 resets the size).
- The order that tells the story: Desk registers → Nurse triages (pick the patient from "Waiting") → Doctor re-triages or
  opens the patient from the board → Doctor records the disposition → the patient leaves the board and the Wall.
- The seven-site overview (the trial coordinator's screen): run `deploy/demo/open-ed.sh --overview` to open a fifth window.

## Options

```bash
deploy/demo/open-ed.sh --hosted        # the hosted demo, https://triagehub-demo.onrender.com
deploy/demo/open-ed.sh --overview      # also the coordinator's seven-site overview window
deploy/demo/open-ed.sh --scale 1       # normal text size (the default 0.75 fits more in each quarter of the screen)
deploy/demo/open-ed.sh --reset         # forget the four devices and set them up again
deploy/demo/open-ed.sh --help
```

- **Hosted:** the hosted app may take up to a minute to wake up; the script waits and says so if it is still asleep. If the
  hosted demo asks for a user name and password (the demo gate), type them in each window once.
- **Run it once.** Running it again opens a second set of windows (the same four devices). To start over, quit the windows
  (Cmd+Q in each) and run it again, or use `--reset`.
- **"Storage not protected" (⚠ in the top bar):** Chrome has not promised to keep this window's saved work. It does not
  matter for the demo; it is the app being honest that an unsent triage could be lost if the browser cleared its storage.

## Check the whole flow automatically

The same story runs as a test, each device in its own browser (`web/e2e/demo-flow.e2e.ts`): it registers a patient, triages
it on the tablet, re-triages it as the doctor, checks the board ("by …", "With"), records the disposition and checks the
wall board and the overview. With the stack running and the demo data loaded:

```bash
cd web && npx playwright test -c playwright.demo.config.ts
```

`1 passed` means the demo works on this stack. Screenshots of every step land in `web/test-results/demo-flow/`. Against
the hosted app: `DEMO_URL=https://triagehub-demo.onrender.com DEMO_GATE_PASSWORD=<the gate password> npx playwright test -c playwright.demo.config.ts`.
A backup video of the four devices side by side: add `DEMO_VIDEO=$PWD/../private/demo-backup.webm` (about two minutes).
