#!/usr/bin/env bash
# What someone looking at the player sees: records its window from outside while it plays and counts the pictures that differ.
#   seen.sh SHOTS_FOLDER NAME...     after each shot-NAME.png appears there; with FFMPEG=program to record with
out=$1; shift
for name in "$@"; do
  for _ in $(seq 480); do [ -e "$out/shot-$name.png" ] && break; sleep 0.25; done
  sleep 0.5
  if [ "$(uname)" = Darwin ]; then
    # The whole screen, of which the window fills the middle.
    from=(-f avfoundation -framerate 60 -capture_cursor 0 -i "Capture screen 0:none"); part="crop=iw*0.3:ih*0.25:iw*0.35:ih*0.3"
  else
    id=$(xwininfo -root -tree | awk '/vlc-redesign|VlcRedesign|VLC Redesigned/ {split($0, a, "  "); if (match($0, / [0-9]+x[0-9]+\+/)) {split(substr($0, RSTART + 1), s, "x"); if (s[1] + 0 > big) {big = s[1] + 0; id = $1}}} END {print id}')
    [ -n "$id" ] || { echo "$name: no window found"; xwininfo -root -tree; continue; }
    from=(-f x11grab -framerate 60 -window_id $((id)) -i "$DISPLAY"); part="crop=iw*0.7:ih*0.5:iw*0.15:ih*0.15"
  fi
  # Only the middle of the picture: the clock and the progress bar would count as movement.
  "${FFMPEG:-ffmpeg}" -nostdin -loglevel error "${from[@]}" -t 4 -vf "$part,scale=480:-2" -f framemd5 - 2>"$out/seen-$name.txt" \
    | awk -v n="$name" '!/^#/ {all++; if ($NF != last) seen++; last = $NF} END {printf "%s: seen %d pictures a second (recorded %d)\n", n, seen / 4, all / 4}'
  cat "$out/seen-$name.txt"
done
