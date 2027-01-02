#!/usr/bin/env bash
# Runs an installed player that finds a newer version, and checks that the newer one is what runs in the end.
#   update.sh PROGRAM NEW_PACKAGES OUT_FOLDER [NEW_VERSION]      a made-up 9.9.9 when no version is given
set -eu
here=$(cd "$(dirname "$0")" && pwd); program=$1; packages=$2; new=${4:-9.9.9}; mkdir -p "$3/settings"; out=$(cd "$3" && pwd)
echo '{ "TelemetryShown": true, "TelemetryDeviceShown": true }' > "$out/settings/settings.json"
python3 "$here/update-server.py" "$new" "$packages" "$out/reports.jsonl" & server=$!; trap 'kill $server' EXIT; sleep 2
export VLC_REDESIGN_SETTINGS_DIR="$out/settings" VLC_REDESIGN_TRACE="$out" VLC_REDESIGN_SCRIPT="$here/update.txt" VLC_REDESIGN_LIBVLCOPTS="--aout=adummy"
export VLC_REDESIGN_UPDATES=http://127.0.0.1:8123/latest VLC_REDESIGN_SITE=http://127.0.0.1:8123
"$program" > "$out/old.txt" 2>&1 & old=$!
# The trace starts afresh with each start, so the old version's goes aside as soon as it says it is ready to go.
for _ in $(seq 800); do grep -qs 'updatecheck download: Ready' "$out/trace.log" && { cp "$out/trace.log" "$out/trace-old.log"; mkdir -p "$out/old"; cp "$out"/shot-*.png "$out/old/" 2>/dev/null || true; }; grep -qs "updatecheck download: Newest $new" "$out/trace.log" && break; sleep 0.15; done
# Missed when the restart is quicker than the look; what the old version reported (below) says the same.
grep 'update' "$out/trace-old.log" || echo "the old version's own words were gone before they could be kept"
echo "== the new version says"; grep 'updatecheck' "$out/trace.log"
grep -q "updatecheck download: Newest $new" "$out/trace.log" || { echo "the new version never ran"; tail -n 40 "$out/trace.log"; tail -n 20 "$out/old.txt"; exit 1; }
for _ in $(seq 40); do grep -q 'script done' "$out/trace.log" && break; sleep 0.5; done; sleep 3
echo "== usage"; cat "$out/reports.jsonl" || true
# From the public version on, the new one may first have to tell about what it sends, and then sends nothing in a test.
[ "$new" = 9.9.9 ] || exit 0
grep -q '"version":"1\.' "$out/reports.jsonl" && grep -q '"about":' "$out/reports.jsonl" && grep -q '"update":1' "$out/reports.jsonl" || { echo "usage was not reported"; exit 1; }
