#!/usr/bin/env bash
# What someone looking at the player sees: records its window from outside while it plays and counts the pictures that differ.
#   seen.sh SHOTS_FOLDER NAME...     after each shot-NAME.png appears there; with FFMPEG=program to record with
# full60 is film60.mp4 in full screen, whose pictures carry their number: there it names the ones that never appeared.
out=$1; shift
for name in "$@"; do
  for _ in $(seq 480); do [ -e "$out/shot-$name.png" ] && break; sleep 0.25; done
  # The rate is also given for what comes out (-r): left to guess it, ffmpeg sometimes took the clock's million a second.
  sleep 0.5; rate=60
  if [ "$(uname)" = Darwin ]; then
    # The whole screen, of which the window fills the middle.
    from=(-f avfoundation -framerate 60 -capture_cursor 0 -i "Capture screen 0:none"); part="crop=iw*0.3:ih*0.25:iw*0.35:ih*0.3,scale=480:-2"
  else
    read -r id width height < <(xwininfo -root -tree | awk '/vlc-redesign|VlcRedesign|VLC Redesigned/ {if (match($0, / [0-9]+x[0-9]+\+/)) {split(substr($0, RSTART + 1), s, /[x+]/); if (s[1] + 0 > big) {big = s[1] + 0; found = $1 " " s[1] " " s[2]}}} END {print found}')
    [ -n "$id" ] || { echo "$name: no window found"; xwininfo -root -tree; continue; }
    at=(-video_size 640x360 -grab_x $(((width - 640) / 2)) -grab_y $(((height - 360) / 2))); part=null
    # Looked at more often than the film changes, or a picture would be missed by the recording and not by the player.
    case $name in
      window60) rate=150;;
      full60)
        "${FFMPEG:-ffmpeg}" -nostdin -loglevel error -f x11grab -framerate 240 -video_size 768x16 -grab_x 576 -grab_y 532 -window_id $((id)) -i "$DISPLAY" -t 5 \
          -vf "scale=12:1:flags=area,format=gray" -r 240 -f rawvideo - 2>"$out/seen-$name.txt" | od -An -v -tu1 -w12 | awk -v n="$name" '
          {v = 0; for (k = 1; k <= 12; k++) v += ($k > 127) * 2 ^ (k - 1); all++
           if (v != last || all == 1) {if (!(v in had)) {had[v]; count++}; if (all == 1) low = v; if (v > high) high = v; last = v; held = 0}
           if (++held > longest) longest = held}
          END {for (i = low; i <= high; i++) if (!(i in had)) {gone++; list = list " " i}
            printf "%s: seen %d pictures a second (recorded %d)\n", n, count / 5, all / 5
            if (gone) printf "%s: %d of %d pictures never appeared:%s\n", n, gone, high - low + 1, substr(list, 1, 300)
            else printf "%s: every picture of %d appeared, each for %d ms at most\n", n, high - low + 1, longest * 1000 / 240}'
        cat "$out/seen-$name.txt"; continue;;
    esac
    from=(-f x11grab -framerate $rate "${at[@]}" -window_id $((id)) -i "$DISPLAY")
  fi
  # Only the middle of the picture: the clock and the progress bar would count as movement.
  "${FFMPEG:-ffmpeg}" -nostdin -loglevel error "${from[@]}" -t 4 -vf "$part" -r $rate -f framemd5 - 2>"$out/seen-$name.txt" \
    | awk -v n="$name" '!/^#/ {all++; if ($NF != last) seen++; last = $NF} END {printf "%s: seen %d pictures a second (recorded %d)\n", n, seen / 4, all / 4}'
  cat "$out/seen-$name.txt"
done
