# 0052: The hosted demo opens with one tap: no PIN, no lock

**Status:** Accepted, 25 Dec 2026. Changes ADR 0028 decisions 2 (the page) and 3 (the PIN). Outside the demo nothing changes: ADR 0009 (shared devices, PIN, lock) stands.

## Context
The live link is opened by people who have never seen the app. The old way in was a separate page with a PIN to remember, and then the real shared-tablet rules: the screen locks after 2 minutes and when its tab is hidden.

A visitor could get stuck with the right PIN. A tap on another kind of screen registers the browser as a new device. The nurse's shift stays on the old device, so the lock screen answers "no open shift on this device", and its only other way out is a real sign-in.

## Decision
1. **`/` is the start screen** for anyone who is not signed in. One tap on a role opens its screen. A tap always wins: once the new role is signed in, the old lock, names and role are dropped, and no half-filled form may ask to stay. Work the last role saved gets 1.5 seconds to be sent; what is left is deleted with the rest. Outside the demo nothing ever deletes unsent work.
2. **No lock in the demo.** The idle lock, the hidden-tab lock and the lock button are off, in the browser and on the server (`Auth:IdleHideSeconds` 0 in `start.sh`). A visitor has nothing private on the screen.
3. **A bar on every screen** shows the role, switches it, and leads back to the start. A session that ends leads there too, never to a sign-in form. The server still ends a session after 15 minutes without a person, so the app sends a sign of life after a tap or a key, at most every 5 minutes.
4. **The web app knows it is the demo from a mark in its own page** (`<meta name="triagehub-demo">`), written only by the hosted image's build. `check-no-demo.mjs` fails any other build that carries it, and fails the hosted build without it.
5. **`/api/v1/try` stays as the way out** of a browser that holds an old copy. It empties the browser's storage for the site and goes to the start screen.

## Considered options
| Option | Why not |
|---|---|
| Ask the server whether this is the demo | The free server sleeps. The first screen would wait up to a minute for the answer. |
| A new variable in `render.yaml` | It does not reach a service that already runs by itself (`deploy/hosted/README.md`). |
| A separate build of the web app for the demo | Two apps to test and keep the same. The mark changes one line of the page. |
| Keep the lock and print the PIN on it | It shows a real feature, but a first visitor meets a wall. The lock is tested, and the real one is unchanged. |

## Consequences
- The demo does not show the PIN and the lock. They exist outside it.
- The mark is no security. Setting it by hand in another deployment gives a start screen whose taps answer 404: the routes exist only with `Demo:Enabled`.
- One change reaches every build: an unknown address now opens the person's own first screen. Before, the page stayed empty.
- A browser that visited before shows the old version once, until its copy updates. `/api/v1/try` skips that.
- **What visitors type stays.** Patients leave the boards after 24 hours, but no job deletes the rows (ADR 0028 decision 6). The start screen asks people not to type real details.
