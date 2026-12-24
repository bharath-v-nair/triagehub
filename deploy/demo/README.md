# Demo on one laptop: one window per device

A real emergency department has separate devices: the registration desk, the nurse's tablet, the doctor's workstation and
the TV at the nurses' station. TriageHub knows each device by its browser, so two windows of the same Chrome profile are
the same device, and the demo breaks. **One browser window is one device.**

There are two ways in:

- **One screen at a time: the demo start page.** Open `http://localhost:8080` while signed out (or
  `http://localhost:8080/api/v1/dev`). It shows one button per screen; one click opens that screen, already signed in.
  Another button in the same window replaces the screen before. Good for showing one screen on a projector.
- **All screens side by side: `open-ed.sh`.** It opens Chrome windows that each have their own Chrome data folder, so each
  one is its own device, already signed in. `open-ed.sh --all` opens all six, in three columns:

| Window (place on screen with `--all`) | Device | Signed in as | Opens | Who uses it |
|---|---|---|---|---|
| **Desk** (top left) | registration desk | DEO | Registration | the data entry operator registers arrivals |
| **Nurse** (top middle) | tablet | Nurse | Triage | the triage nurse picks the zone |
| **Doctor** (bottom left) | laptop | Doctor | Zone board | the ED doctor, most urgent first |
| **Wall** (bottom middle) | staff wall TV | nobody (a screen) | Staff wall board | nurses and doctors at the station |
| **Waiting room** (top right) | waiting-room TV | nobody (a screen) | "Now calling" display | patients and relatives |
| **Overview** (bottom right) | laptop | Coordinator | Seven-site overview | the trial coordinator |

Without `--all` it opens the first four in two columns (bigger windows); `--waiting-room` and `--overview` add one each, on
top of the middle. The two TVs are separate kinds of device: the waiting-room TV is never paired as the staff wall TV.

Everything is synthetic. The data folders are in `~/Library/Application Support/TriageHub demo/` and never touch your own
Chrome profile.

## Before a demo (about 15 minutes before)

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
5. The study data for the data analyst (the whole trial in a 1 in 20 sample, with planted errors): once per database. It may run
   again: arrivals that are there already are skipped. Then press **Refresh** in Data checks.

   ```bash
   dotnet run --project tools/Synthetic -- load --profile study
   ```
6. (Older one-off load, kept for tests: `load --profile demo` writes the same last 8 hours once, but nobody re-triages those
   patients afterwards, so after about half an hour more of them show "Re-triage … late". Use `live` for a demo.)
7. Open all six windows:
   ```bash
   deploy/demo/open-ed.sh --all
   ```
   Each window shows the start page ("Open a screen") for a moment, then its screen. The first time, Chrome may show a
   welcome page in a window: close that tab.

If a screen locks (the padlock screen), tap the name and type the PIN **4821**. The lock screen shows it as "Demo PIN: 4821"
(on a demo stack only). The coordinator's window asks for the password `dev-only-pass` instead.

## During the demo

- Click a window to bring it forward; press **Cmd+Ctrl+F** in it for full screen, and again to go back to the grid.
- To show one screen bigger, press **Cmd+Plus** in that window (Cmd+0 resets the size).
- The order that tells the story: Desk registers → Nurse triages (pick the patient from "Waiting") → Doctor re-triages or
  opens the patient from the board → Doctor records the disposition → the patient leaves the board and the Wall.
- The seven-site overview (the trial coordinator's screen) is the bottom-right window with `--all`.
- A screen closed by mistake: open `http://localhost:8080/api/v1/dev` in that window and click its button again.

## Options

```bash
deploy/demo/open-ed.sh --all           # all six screens in three columns
deploy/demo/open-ed.sh                 # the four ED screens only, in two columns (bigger)
deploy/demo/open-ed.sh --waiting-room  # the four, plus the waiting-room TV on top
deploy/demo/open-ed.sh --overview      # the four, plus the coordinator's seven-site overview on top
deploy/demo/open-ed.sh --hosted --all  # the hosted demo, https://triagehub-demo.onrender.com
deploy/demo/open-ed.sh --scale 1       # normal text size (the default 0.75 fits more in each quarter of the screen)
deploy/demo/open-ed.sh --reset         # forget the demo devices and set them up again
deploy/demo/open-ed.sh --help
```

- **Hosted:** the hosted app may take up to a minute to wake up; the script waits and says so if it is still asleep. If the
  hosted demo asks for a user name and password (the demo gate), type them in each window once.
- **Run it once.** Running it again opens a second set of windows (the same devices). To start over, quit the windows
  (Cmd+Q in each) and run it again, or use `--reset`.
- **"Storage not protected" (⚠ in the top bar):** Chrome has not promised to keep this window's saved work. It does not
  matter for the demo; it is the app being honest that an unsent triage could be lost if the browser cleared its storage.

## Check the start page automatically

Each button of the start page is checked against the running stack: it lands on its screen, signed in; the waiting-room TV
reads the display and not the wall board; the lock screen shows the demo PIN (`web/e2e/demo-start.e2e.ts`, about a minute):

```bash
cd web && npx playwright test -c playwright.demo.config.ts demo-start
```

## Check the whole flow automatically

The same story runs as a test, each device in its own browser (`web/e2e/demo-flow.e2e.ts`): it registers a patient, triages
it on the tablet, re-triages it as the doctor, checks the board ("by …", "With"), records the disposition and checks the
wall board and the overview. With the stack running and the demo data loaded:

```bash
cd web && npx playwright test -c playwright.demo.config.ts demo-flow
```

`1 passed` means the demo works on this stack. Screenshots of every step land in `web/test-results/demo-flow/`. Against
the hosted app: `DEMO_URL=https://triagehub-demo.onrender.com DEMO_GATE_PASSWORD=<the gate password> npx playwright test -c playwright.demo.config.ts`.
A backup video of the four devices side by side: add `DEMO_VIDEO=$PWD/../private/demo-backup.webm` (about two minutes).
