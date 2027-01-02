#!/usr/bin/env bash
# Goes through the first start, makes the player the default there, asks the system whether it is, and opens a film and a
# song as a double-click would. Changes the defaults of the user it runs as.
#   default-player.sh APP_FOLDER FILM SONG OUT_FOLDER      OPENER="gio open" on Linux: as GNOME does, instead of xdg-open alone
set -u
here=$(cd "$(dirname "$0")" && pwd); film=$(cd "$(dirname "$2")" && pwd)/$(basename "$2"); song=$(cd "$(dirname "$3")" && pwd)/$(basename "$3"); bad=0
# The Mac asks about every type: answered here as its user would, by the button that says "Use".
if [ "$(uname)" = Darwin ]; then
  mkdir -p out; (for n in $(seq 300); do
    [ -e out/asking.png ] || [ "$(osascript -e 'tell application "System Events" to exists window 1 of process "CoreServicesUIAgent"' 2>/dev/null)" != true ] || screencapture -x out/asking.png
    osascript -e 'tell application "System Events" to tell process "CoreServicesUIAgent" to click (first button of window 1 whose name starts with "Use")' >/dev/null 2>"/tmp/asked.txt"; sleep 0.4; done) &
  asker=$!; trap 'kill $asker 2>/dev/null; tail -n 2 /tmp/asked.txt' EXIT
fi
LIMIT=110 bash "$here/run.sh" "$1" "$here/welcome.txt" "$4" || exit 1
out=$(cd "$4" && pwd); [ ! -e out/asking.png ] || mv out/asking.png "$out/"
for f in "$film" "$song"; do
  if [ "$(uname)" = Darwin ]; then
    app=$(swift - "$f" <<< 'import AppKit
print(NSWorkspace.shared.urlForApplication(toOpen: URL(fileURLWithPath: CommandLine.arguments[1]))?.path ?? "nothing")')
    [[ $app == *"VLC Redesigned.app" ]] || bad=1
  else
    app=$(xdg-mime query default "$(xdg-mime query filetype "$f")"); [ "$app" = vlc-redesigned.desktop ] || bad=1
  fi
  echo "$(basename "$f") opens in $app"
done
# Opened by the system, and it plays.
for f in "$film" "$song"; do
  to="$out/opened-${f##*.}"; mkdir -p "$to/settings"; echo '{ "FirstRun": false }' > "$to/settings/settings.json"; printf 'waitplaying 20000\nwait 1500\nshot opened\nwait 500\nquit\n' > "$to/script.txt"
  export VLC_REDESIGN_SETTINGS_DIR="$to/settings" VLC_REDESIGN_TRACE="$to" VLC_REDESIGN_SCRIPT="$to/script.txt" VLC_REDESIGN_LIBVLCOPTS=--aout=adummy
  # A player still closing would take the file itself, without what it is told here.
  if [ "$(uname)" = Darwin ]; then for _ in $(seq 60); do pgrep -f "VLC Redesigned.app/Contents/MacOS" >/dev/null || break; sleep 0.5; done; open --env VLC_REDESIGN_SETTINGS_DIR="$to/settings" --env VLC_REDESIGN_TRACE="$to" --env VLC_REDESIGN_SCRIPT="$to/script.txt" --env VLC_REDESIGN_LIBVLCOPTS=--aout=adummy "$f"
  # The screen stays until the player is done: some openers leave at once.
  else xvfb-run -a -s "-screen 0 1600x1000x24" bash -c '${OPENER:-xdg-open} "$1"; for _ in $(seq 100); do grep -q "script done" "$2/trace.log" 2>/dev/null && break; sleep 0.25; done' _ "$f" "$to" & fi
  for _ in $(seq 120); do grep -q 'script done' "$to/trace.log" 2>/dev/null && break; sleep 0.25; done
  if grep -q 'script done' "$to/trace.log" && ! grep -qE 'timed out|script failed' "$to/trace.log"; then echo "$(basename "$f"): opened and plays"
  else echo "$(basename "$f"): does not play"; tail -n 12 "$to/trace.log"; bad=1; fi
  sleep 1
done
exit $bad
