#!/usr/bin/env bash
# Checks the Azure files without Azure: no account, no sign-in, nothing is created. CI runs the same script.
#   deploy/azure/check.sh            needs curl and python3; fetches the official Bicep tool once into a cache folder
set -euo pipefail
cd "$(dirname "$0")"

version=v0.50.24
case "$(uname -s)-$(uname -m)" in
  Darwin-arm64) asset=bicep-osx-arm64 sum=73ad379452de172d53c552efd2c5352bd544fe375c03c4d76e38729646e4cd71 ;;
  Linux-x86_64) asset=bicep-linux-x64 sum=34ed5bae619f0f3ed2a131ea8b297a4a7236ca848ff31118a36732b52885a01f ;;
  *) echo "No pinned Bicep tool for this computer" >&2; exit 1 ;;
esac
cache="${BICEP_CACHE:-${XDG_CACHE_HOME:-$HOME/.cache}/triagehub-bicep}/$version"
bicep="$cache/$asset"
right() { [[ "$(python3 -c 'import hashlib,sys; print(hashlib.sha256(open(sys.argv[1],"rb").read()).hexdigest())' "$bicep")" == "$sum" ]]; }
if [[ ! -f "$bicep" ]]; then
  mkdir -p "$cache"
  curl -fsSL --retry 3 --retry-all-errors -o "$bicep" "https://github.com/Azure/bicep/releases/download/$version/$asset"
fi
right || { rm -f "$bicep"; echo "The Bicep tool does not have the expected checksum; deleted it" >&2; exit 1; }
chmod +x "$bicep"

out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT

echo "Build and lint (a warning fails too)"
"$bicep" build main.bicep --outfile "$out/main.json" 2>&1 | tee "$out/messages"
"$bicep" lint main.bicep 2>&1 | tee -a "$out/messages"
[[ ! -s "$out/messages" ]] || exit 1

echo "Format"
for file in *.bicep; do
  "$bicep" format "$file" --stdout | cmp -s - "$file" || { echo "$file: run bicep format" >&2; exit 1; }
done

echo "Example values (passwords made up for this run)"
for who in ADMIN OWNER APP SYSTEM ANALYST; do
  export "TH_DB_${who}_PASSWORD=$(python3 -c 'import secrets; print(secrets.token_hex(24))')"
done
"$bicep" build-params example.bicepparam --outfile "$out/example.json" 2>&1 | tee "$out/messages"
[[ ! -s "$out/messages" ]] || exit 1

echo "Rules of our own"
python3 check.py "$out/main.json"
