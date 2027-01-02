#!/usr/bin/env bash
# Runs the player with a test script in a fresh settings folder and keeps what it wrote: trace.log, shot-NAME.png (the
# window as the player draws it) and screen-NAME.png (the whole screen at that moment).
#   run.sh APP_FOLDER SCRIPT OUT_FOLDER [media file...]
set -u
# No screen: start this script again inside a virtual one (xvfb-run is a sh script, which drops exported bash functions).
if [ "$(uname)" = Linux ] && [ -z "${DISPLAY:-}" ]; then
  VIRTUAL=1 exec xvfb-run -a -s "-screen 0 1600x1000x24" bash "$0" "$@"
fi
here=$(cd "$(dirname "$0")" && pwd)
app=$(cd "$1" && pwd)/VlcRedesign; script=$(cd "$(dirname "$2")" && pwd)/$(basename "$2")
rm -rf "$3"; mkdir -p "$3/settings"; out=$(cd "$3" && pwd); shift 3
cp "${SETTINGS:-$here/settings.json}" "$out/settings/settings.json"
export VLC_REDESIGN_SETTINGS_DIR="$out/settings" VLC_REDESIGN_TRACE="$out" VLC_REDESIGN_SCRIPT="$script" 
# REAL=1: the sound output the system has, or none.
[ -n "${REAL:-}" ] || export VLC_REDESIGN_LIBVLCOPTS="--aout=adummy"
export APP="$app" OUT="$out"
[ -x "$app" ] || chmod +x "$app"

photo() { # the whole screen, where there is a program for it
  if [ "$(uname)" = Darwin ]; then screencapture -x "$1" || touch "$1"
  elif command -v import >/dev/null; then import -window root "$1"; fi
}
play() {
  local limit=${LIMIT:-120}
  # OPEN=1 (Mac): by way of the system, as the Finder does. A program a script starts counts as less urgent there: its timers
  # come tens of milliseconds late and the film loses pictures that nobody at a Mac would miss.
  if [ -n "${OPEN:-}" ]; then
    local vars=() v; for v in SETTINGS_DIR TRACE SCRIPT LIBVLCOPTS CARD_COLOURS; do v=VLC_REDESIGN_$v; [ -z "${!v:-}" ] || vars+=(--env "$v=${!v}"); done
    open -n -W -a "${APP%/Contents/MacOS/*}" --stdout "$OUT/output.txt" --stderr "$OUT/errors.txt" "${vars[@]}" --args "$@" &
  else "$APP" "$@" >"$OUT/output.txt" 2>&1 & fi
  local pid=$! waited=0
  while kill -0 $pid 2>/dev/null; do
    sleep 0.25; waited=$((waited + 1))
    for s in "$OUT"/shot-*.png; do
      local n=${s##*/shot-}   # no program for this: dozens a second would be started while the film plays
      [ -e "$s" ] && [ ! -e "$OUT/screen-$n" ] && photo "$OUT/screen-$n"
    done
    if [ $waited -gt $((limit * 4)) ]; then echo "still running after $limit s: stopped"; [ -z "${OPEN:-}" ] || pkill -9 VlcRedesign; kill -9 $pid; wait $pid 2>/dev/null; return 124; fi
  done
  wait $pid
}
if [ -n "${VIRTUAL:-}" ]; then
  command -v openbox >/dev/null && { openbox >/dev/null 2>&1 & }
  command -v picom >/dev/null && { picom --backend xrender >/dev/null 2>&1 & }
  sleep 1
fi
play "$@"; code=$?
[ -z "${VIRTUAL:-}" ] || kill $(jobs -p) 2>/dev/null
echo "== $(basename "$script") exit $code"
head -n 40 "$out/output.txt"
grep -E '^# [0-9.]+ ' "$out/trace.log" | grep -v ' MARK ' | tail -n 60
[ $code -eq 0 ] || exit $code
if grep -qE 'script failed|NOT FOUND|waitplaying timed out' "$out/trace.log"; then echo "the script did not run through"; exit 1; fi
if grep -qE 'reverse stop .* decoded=0 ' "$out/trace.log"; then echo "reverse playback showed nothing"; exit 1; fi
grep -q 'script done' "$out/trace.log" || { echo "the script never ran"; exit 1; }