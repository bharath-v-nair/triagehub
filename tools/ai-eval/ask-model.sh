#!/usr/bin/env bash
# Asks one real model one question for the data assistant's eval (tests/TriageHub.Integration.Tests/DataEvalTests.cs):
# the whole conversation comes in on stdin, the answer goes out on stdout. It calls the Command Code CLI ("cmd"), which
# needs its own login; to use another model, write a script with the same stdin and stdout.
#   EVAL_CACHE  folder for the answers (default ~/.cache/triagehub-eval). A conversation already answered is never sent
#               again, so a stopped run loses nothing. Delete the folder to ask afresh.
# It calls the model only off-peak: on weekdays from 06:30 to 09:30 and 11:30 to 15:30 IST it exits 75 without a call
# (https://api-docs.deepseek.com/quick_start/pricing). Answers already in the cache are still given.
# The first refused call (a plan limit, a login or a network fault) writes a "stopped" file, and every later call exits 75
# without calling the model. Read the file, then delete it to go on.
set -euo pipefail
umask 077
cache="${EVAL_CACHE:-$HOME/.cache/triagehub-eval}"
mkdir -p "$cache/empty"
prompt="$(cat)"
key="$(printf '%s' "$prompt" | shasum -a 256 | cut -d' ' -f1)"
answer="$cache/deepseek-v4.1-flash-$key.json"
own="$cache/$key.$$" # two runs can ask the same question at the same time
if [[ ! -s "$answer" ]]; then
  read -r day clock <<< "$(TZ=Asia/Kolkata date '+%u %H%M')"
  clock=$((10#$clock))
  if ((day <= 5 && ((clock >= 630 && clock < 930) || (clock >= 1130 && clock < 1530)))); then
    echo "Peak hours (weekdays 06:30-09:30 and 11:30-15:30 IST): no call." >&2
    exit 75
  fi
  [[ ! -e "$cache/stopped" ]] || { echo "Stopped earlier: $(head -c 300 "$cache/stopped")" >&2; exit 75; }
  # An empty folder: the CLI must not read this repository's files into the prompt.
  if (cd "$cache/empty" && cmd -p "$prompt" -m deepseek/deepseek-v4.1-flash -t --skip-onboarding --no-auto-update \
        --max-turns 1 --no-session --no-skills --no-plugins --safe-mode --output-format json < /dev/null) \
        > "$own.out" 2> "$own.err" \
      && tail -n 1 "$own.out" | jq -e 'select(.type == "result" and .subtype == "success" and (.finalText // "") != "") | {finalText, usage, durationMs}' > "$own.tmp"; then
    jq --arg at "$(date -u +%Y-%m-%dT%H:%M:%SZ)" '. + {at: $at, model: "deepseek/deepseek-v4.1-flash"}' "$own.tmp" > "$own.json"
    mv "$own.json" "$answer"
    rm -f "$own.tmp" "$own.out" "$own.err"
  else
    rm -f "$own.tmp"
    { tail -c 500 "$own.err"; tail -c 500 "$own.out"; } > "$cache/stopped"
    echo "The model command failed: $(head -c 300 "$cache/stopped")" >&2
    exit 75
  fi
fi
# Time and tokens of the call, also when the answer comes from the cache. The tokens hold the CLI's own system text.
jq -c '{durationMs, inputTokens: .usage.inputTokens, outputTokens: .usage.outputTokens}' "$answer" >&2
jq -r .finalText "$answer"
