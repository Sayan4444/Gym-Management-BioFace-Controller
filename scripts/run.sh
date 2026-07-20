#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
LOCK="$ROOT/.bioface.lock"
APP_PID=""

cleanup() {
  if [[ -n "$APP_PID" ]] && kill -0 "$APP_PID" 2>/dev/null; then
    kill -INT "$APP_PID" 2>/dev/null || true
    sleep 2
    kill -TERM "$APP_PID" 2>/dev/null || true
  fi
  wineserver -k 2>/dev/null || true
}

cd "$ROOT"
exec 9>"$LOCK"
if ! flock -n 9; then
  echo "BioFace service is already running from scripts/run.sh." >&2
  exit 1
fi

if pgrep -f 'BioFacePoc\.exe|BioFaceCommandRunner\.exe' >/dev/null; then
  echo "BioFace/Wine process is already running. Stop old processes first:" >&2
  echo "  pkill -f BioFacePoc.exe; pkill -f BioFaceCommandRunner.exe; wineserver -k" >&2
  exit 1
fi

"$ROOT/scripts/build.sh"
trap cleanup INT TERM EXIT

WINEDEBUG=-all wine ./bin/BioFacePoc.exe > >(
  sed -u \
  -e '/^Unknown heap type: #LWWg\r\{0,1\}$/d' \
  -e '/^Unknown heap type: #eqpyt\r\{0,1\}$/d' \
  -e '/^\r\{0,1\}$/d'
) 2>&1 &
APP_PID=$!
wait "$APP_PID"
