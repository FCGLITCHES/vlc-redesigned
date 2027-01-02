#!/usr/bin/env bash
# Installs the last public version, uses it, puts the new one over it, and checks that the user's own things are still there.
#   from-public.sh PUBLIC_SETUP NEW_SETUP NEW_VERSION OUT_FOLDER
set -eu
[ "${GITHUB_ACTIONS:-}" = true ] || { echo "only for a test machine: this replaces the installed app and its settings"; exit 1; }
here=$(cd "$(dirname "$0")" && pwd); old=$1; new=$2; version=$3; mkdir -p "$4"; out=$(cd "$4" && pwd)
app="$LOCALAPPDATA/Programs/VLC Redesigned"; mine="$APPDATA/VlcRedesign/settings.json"; rm -rf "$APPDATA/VlcRedesign"
python3 "$here/update-server.py" "$version" "$out" "$out/reports.jsonl" & server=$!; trap 'kill $server' EXIT; sleep 2
export VLC_REDESIGN_TRACE="$(cygpath -w "$out")" VLC_REDESIGN_SCRIPT="$(cygpath -w "$out/script.txt")" VLC_REDESIGN_LIBVLCOPTS="--aout=adummy"
export VLC_REDESIGN_UPDATES=http://127.0.0.1:8123/latest VLC_REDESIGN_SITE=http://127.0.0.1:8123
run() { printf '%s\n' "$@" > "$out/script.txt"; timeout 90 "$app/VlcRedesign.exe" > "$out/said.txt" 2>&1 || { echo "the app ended with $?"; tail -n 30 "$out/trace.log" "$out/said.txt"; exit 1; }; }

"$old" //VERYSILENT //SUPPRESSMSGBOXES //NORESTART
run "wait 3000" "closedialogs" "quit"
python3 - "$mine" <<'P'
import json, sys
s = json.load(open(sys.argv[1], encoding="utf-8-sig"))
s.update(Volume=42, Recent=[r"C:\films\One.mkv", r"C:\films\Zwei ü.mp4"], ResumePositions={r"C:\films\One.mkv": 754000}, FirstRun=False)
s["General"]["Values"].update({"general.theme": "Light", "interface.ontop": "true"})
s["Video"]["Contrast"] = 1.2
json.dump(s, open(sys.argv[1], "w", encoding="utf-8"))
P
run "wait 3000" "closedialogs" "quit"; cp "$mine" "$out/before.json"; rm -f "$out/reports.jsonl"

"$new" //VERYSILENT //SUPPRESSMSGBOXES //NORESTART
run "wait 4000" "vshot notice" "closedialogs" "wait 1500" "vshot start" "quit"; cp "$mine" "$out/after.json"
python3 - "$out/before.json" "$out/after.json" <<'P'
import json, sys
a, b = (json.load(open(p, encoding="utf-8-sig")) for p in sys.argv[1:])
bad = 0
def same(name, x, y):
    global bad
    ok = x == y; bad += not ok; print("ok  " if ok else "LOST", name, y if ok else f"{x} -> {y}")
for k in "Volume", "Recent", "ResumePositions", "Profile", "Layout": same(k, a[k], b[k])
for k, v in a["General"]["Values"].items(): same(k, v, b["General"]["Values"].get(k))
for part in "Playback", "Video", "Audio", "Subtitles", "Library":
    for k, v in a[part].items(): same(f"{part}.{k}", v, b[part].get(k))
assert a["Volume"] == 42 and a["General"]["Values"]["general.theme"] == "Light", "the public version did not keep them itself"
assert b["TelemetryShown"], "nobody was told about telemetry"
sys.exit(bad > 0)
P
[ ! -s "$out/reports.jsonl" ] || { echo "something was sent although the notice was closed without an OK:"; cat "$out/reports.jsonl"; exit 1; }
powershell -NoProfile -Command "(Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object DisplayName -like 'VLC Redesigned*').DisplayVersion" | tee "$out/installed.txt"
[ "$(tr -d '\r' < "$out/installed.txt")" = "$version" ]
# Away again, so that what comes next starts on a clean computer. The settings stay, as people expect of an uninstall.
"$app/unins000.exe" //VERYSILENT //SUPPRESSMSGBOXES //NORESTART
# It goes on in the background and takes its own file last: installing before that runs into files that are just being removed.
for _ in $(seq 120); do [ -e "$app/unins000.exe" ] || break; sleep 0.5; done
[ ! -e "$app/unins000.exe" ] && [ ! -e "$app/VlcRedesign.exe" ] && [ -e "$mine" ]
