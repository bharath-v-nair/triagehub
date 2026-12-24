#!/usr/bin/env bash
# Tests watch-ready.sh against a small local server that plays both the app and the chat webhook. Needs python3 and curl.
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"; work="$(mktemp -d)"; server=""
trap '[[ -n "$server" ]] && kill "$server" 2>/dev/null; rm -r "$work"' EXIT
echo ok > "$work/mode"; : > "$work/messages"

cat > "$work/server.py" <<'PY'
import http.server, json, pathlib, sys
work = pathlib.Path(sys.argv[1])
class Handler(http.server.BaseHTTPRequestHandler):
    count = 0
    def reply(self, code, body=b''):
        self.send_response(code); self.send_header('Content-Length', str(len(body))); self.end_headers(); self.wfile.write(body)
    def do_GET(self):
        mode = (work / 'mode').read_text().strip()
        if mode == 'flapping': # one good answer in three
            Handler.count += 1
            mode = 'ok' if Handler.count % 3 == 0 else 'down'
        self.reply(200 if mode in ('ok', 'odd') else 503, {'ok': b'Healthy', 'odd': b'<html>'}.get(mode, b'Unhealthy'))
    def do_POST(self):
        text = json.loads(self.rfile.read(int(self.headers['Content-Length'])))['text']
        if (work / 'refuse').exists(): return self.reply(302)
        with open(work / 'messages', 'a') as f: f.write(text + '\n')
        self.reply(200)
    def log_message(self, *a): pass
httpd = http.server.HTTPServer(('127.0.0.1', 0), Handler)
(work / 'port').write_text(str(httpd.server_port))
httpd.serve_forever()
PY
python3 "$work/server.py" "$work" & server=$!
for _ in $(seq 100); do [[ -s "$work/port" ]] && break; sleep 0.1; done
app="http://127.0.0.1:$(cat "$work/port")"

failed=0
# check <what> <exit code> <messages so far> <text in the last message>
check() {
  local code count last
  ALERT_URL="${hook-$app/hook}" GRACE="${grace:-0}" STEP="${step:-0.2}" STATE="${state:-$work/state}" "$here/watch-ready.sh" "$app" > "$work/out" 2>&1; code=$?
  count="$(wc -l < "$work/messages" | tr -d ' ')"; last="$(tail -1 "$work/messages")"
  if [[ "$code" == "$2" && "$count" == "$3" && "$last" == *"${4:-}"* ]]; then echo "ok    $1"
  else echo "FAIL  $1: exit $code, $count messages, last: $last"; cat "$work/out"; failed=1; fi
}

check "up: silent" 0 0
echo down > "$work/mode"; touch "$work/refuse"
check "down, but the message cannot be sent" 2 0
rm "$work/refuse"
check "down: the message goes out at the next run" 1 1 "cannot use its database"
check "still down: no second message" 1 1
REMIND=0 check "still down: a reminder when it is due" 1 2 "is DOWN"
echo ok > "$work/mode"
check "back: one message" 0 3 "is back"
check "up again: silent" 0 3
echo odd > "$work/mode"
check "200 with another page is not healthy" 1 4 "unexpected answer (200)"
echo ok > "$work/mode"; check "back" 0 5 "is back"
echo down > "$work/mode"; (sleep 2; echo ok > "$work/mode") &
grace=20 check "a short stop inside the grace time: silent" 0 5
echo flapping > "$work/mode"
grace=2 check "one good answer now and then is down" 1 6 "is DOWN"
check "and one good answer does not end it" 1 6
echo down > "$work/mode"
echo '1766600000|25 Dec "|abc' > "$work/state"
check "a damaged state file: still tells" 1 7 "is DOWN"
echo "$(( $(date +%s) - 600 ))|then|$(( $(date +%s) + 9999 ))" > "$work/state"
check "a clock that was wrong: still tells" 1 8 "Since then"
echo ok > "$work/mode"; check "the time it was down" 0 9 "about 10 minutes"
echo down > "$work/mode"
state=/dev/null/state check "no place for the state: tells, and says so" 1 10 "repeats this message"
echo down > "$work/mode"
hook="" check "no webhook: exit code only" 1 10
kill "$server"; wait "$server" 2>/dev/null; server=""
REMIND=0 hook="" check "nothing listens" 1 10
grep -q "nothing listens there" "$work/out" || { echo "FAIL  the reason is missing"; failed=1; }
exit "$failed"
