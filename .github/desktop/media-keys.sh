#!/usr/bin/env bash
# The desktop's media controls (MPRIS): run inside dbus-run-session with the folder, the output and a video.
set -u
here=$(cd "$(dirname "$0")" && pwd)
bash "$here/run.sh" "$1" "$here/media-keys.txt" "$2" "$3" & run=$!
p=(playerctl -p vlc_redesigned); ok=0
for _ in $(seq 40); do [ "$("${p[@]}" status 2>/dev/null)" = Playing ] && ok=1 && break; sleep 0.5; done
[ $ok = 1 ] || echo "the player never showed up on the session bus as Playing"
"${p[@]}" metadata
"${p[@]}" pause; sleep 1; s=$("${p[@]}" status); echo "after pause: $s"; [ "$s" = Paused ] || ok=0
"${p[@]}" position 5; sleep 1; echo "position: $("${p[@]}" position)"
"${p[@]}" play; sleep 1; s=$("${p[@]}" status); echo "after play: $s"; [ "$s" = Playing ] || ok=0
wait $run || ok=0
[ $ok = 1 ]