#!/usr/bin/env bash
# Opens the emergency department demo: one Chrome window per device, each with its own Chrome data folder, so each
# window is a separate device to TriageHub (its own device cookie, session, outbox and offline copy).
#   Desk (DEO, registration desk) | Nurse (tablet)
#   Doctor (laptop)               | Wall (nurses' station TV)
# --all: six windows in three columns, adding the waiting-room TV and the coordinator's seven-site overview.
# Each window opens the demo start page with its device and role in the address (#device=…&role=…), which sets the
# browser up as that device (first run only) and signs in. Synthetic data only. Use: deploy/demo/README.md.
set -euo pipefail

usage() {
  cat <<'USAGE'
Usage: deploy/demo/open-ed.sh [--hosted | --url URL] [--all | --overview | --waiting-room] [--scale N] [--screen WxH] [--reset]
  (no option)  the local stack, http://localhost:8080
  --hosted     the hosted demo, https://triagehub-demo.onrender.com
  --url URL    any other address of the app
  --all        all six screens side by side, in three columns: the four below, the waiting-room TV and the overview
  --overview   also open the trial coordinator's seven-site overview (laptop), on top of the middle
  --waiting-room  also open the waiting-room TV (patients' token screen), on top of the middle
  --scale N    page scale inside each window (default 0.75: more of each screen fits a quarter of the laptop)
  --screen WxH screen size in points (default 1470x956, a MacBook Air 13")
  --reset      close the demo windows' data first, so every window is set up again as a new device
USAGE
}

BASE_URL="http://localhost:8080"
SCALE="0.75"
SCREEN="1470x956"
OVERVIEW=0
WAITING=0
ALL=0
RESET=0
while [[ $# -gt 0 ]]; do
  case "$1" in
    --hosted) BASE_URL="https://triagehub-demo.onrender.com" ;;
    --url) BASE_URL="${2:?--url needs an address}"; shift ;;
    --all) ALL=1 ;;
    --overview) OVERVIEW=1 ;;
    --waiting-room) WAITING=1 ;;
    --scale) SCALE="${2:?--scale needs a number, e.g. 0.75}"; shift ;;
    --screen) SCREEN="${2:?--screen needs WIDTHxHEIGHT, e.g. 1470x956}"; shift ;;
    --reset) RESET=1 ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown option: $1" >&2; usage >&2; exit 2 ;;
  esac
  shift
done
BASE_URL="${BASE_URL%/}"
if ! [[ "$SCALE" =~ ^[0-9]+(\.[0-9]+)?$ ]]; then echo "--scale needs a number, e.g. 0.75" >&2; exit 2; fi
if ! [[ "$SCREEN" =~ ^[0-9]+x[0-9]+$ ]]; then echo "--screen needs WIDTHxHEIGHT, e.g. 1470x956" >&2; exit 2; fi

CHROME_APP="Google Chrome"
if ! open -Ra "$CHROME_APP" 2>/dev/null; then
  echo "Google Chrome is not installed. Install it from https://www.google.com/chrome/ and run this again." >&2
  exit 1
fi

# Fail early, in words, when the app is not answering (the stack is down, or the hosted app is still waking up).
if ! curl -fsS --max-time 60 -o /dev/null "$BASE_URL/health/live" 2>/dev/null; then
  echo "TriageHub is not answering at $BASE_URL." >&2
  if [[ "$BASE_URL" == http://localhost* ]]; then
    echo "Start it first: docker compose up -d --wait   (in the project folder), then run this again." >&2
  else
    echo "The hosted app may still be waking up (up to a minute). Wait, then run this again." >&2
  fi
  exit 1
fi

PROFILES_DIR="$HOME/Library/Application Support/TriageHub demo"
if [[ "$RESET" == 1 ]]; then
  # Only this script's own folders; quit their windows first, or Chrome keeps the old data.
  pkill -f -- "--user-data-dir=$PROFILES_DIR/" 2>/dev/null || true
  sleep 1
  rm -rf "$PROFILES_DIR"
fi
mkdir -p "$PROFILES_DIR"

# A MacBook Air 13" screen is 1470×956 points (--screen for another); the menu bar takes the top 38. Two rows; two
# columns, or three with --all.
SCREEN_W="${SCREEN%x*}"
SCREEN_H="${SCREEN#*x}"
TOP=38
COLS=$(( ALL == 1 ? 3 : 2 ))
COL_W=$(( SCREEN_W / COLS ))
ROW_H=$(( (SCREEN_H - TOP) / 2 ))
ROW2=$(( TOP + ROW_H ))
col() { echo $(( $1 * COL_W )); }

open_window() { # name device role x y w h
  local name="$1" device="$2" role="$3" x="$4" y="$5" w="$6" h="$7"
  local hash="device=$device"
  [[ -n "$role" ]] && hash="$hash&role=$role"
  open -na "$CHROME_APP" --args \
    --user-data-dir="$PROFILES_DIR/$name" \
    --no-first-run --no-default-browser-check --disable-search-engine-choice-screen \
    --window-name="TH $name" \
    --window-position="$x,$y" --window-size="$w,$h" \
    --force-device-scale-factor="$SCALE" \
    --new-window "$BASE_URL/api/v1/dev#$hash"
}

# Each TV is its own kind of device: the waiting-room display is never paired as the staff wall board.
OPENED="Desk, Nurse, Doctor, Wall"
open_window "Desk"   desk       DEO    "$(col 0)" "$TOP"  "$COL_W" "$ROW_H"
open_window "Nurse"  tablet     Nurse  "$(col 1)" "$TOP"  "$COL_W" "$ROW_H"
open_window "Doctor" laptop     Doctor "$(col 0)" "$ROW2" "$COL_W" "$ROW_H"
open_window "Wall"   wall_board ""     "$(col 1)" "$ROW2" "$COL_W" "$ROW_H"
MID_X=$(( COL_W / 2 ))
MID_Y=$(( TOP + ROW_H / 2 ))
if [[ "$ALL" == 1 ]]; then
  open_window "Waiting room" display ""         "$(col 2)" "$TOP"  "$COL_W" "$ROW_H"
  open_window "Overview"     laptop Coordinator "$(col 2)" "$ROW2" "$COL_W" "$ROW_H"
  OPENED="$OPENED, Waiting room, Overview"
else
  if [[ "$WAITING" == 1 ]]; then
    open_window "Waiting room" display "" "$MID_X" "$MID_Y" "$COL_W" "$ROW_H"
    OPENED="$OPENED, Waiting room"
  fi
  if [[ "$OVERVIEW" == 1 ]]; then
    open_window "Overview" laptop Coordinator $(( MID_X + 40 )) $(( MID_Y + 40 )) "$COL_W" "$ROW_H"
    OPENED="$OPENED, Overview"
  fi
fi

echo "Opened the demo windows for $BASE_URL ($OPENED)."
echo "PIN when a screen locks: 4821. Close them all: quit each window (Cmd+Q in that window)."
