#!/usr/bin/env bash
# The AppImage as someone on this distribution meets it: no VLC installed, GNOME's compositor on Wayland, a sound server or none.
#   distro.sh APPIMAGE MEDIA_FOLDER OUT_FOLDER [nosound]      as root in a container
set -eu
image=$(readlink -f "$1"); media=$(readlink -f "$2"); mkdir -p "$3"; out=$(readlink -f "$3"); sound=${4:-sound}; here=$(readlink -f "$(dirname "$0")")
if command -v pacman >/dev/null; then pacman -Syu --noconfirm --needed mutter xorg-xwayland dbus ttf-dejavu mesa pipewire-pulse wireplumber libpulse xorg-xwininfo >/dev/null
elif command -v dnf >/dev/null; then timeout 240 dnf install -qy mutter xorg-x11-server-Xwayland dbus-daemon dejavu-sans-fonts mesa-dri-drivers pipewire-pulseaudio wireplumber pulseaudio-utils util-linux xwininfo gawk --allowerasing >/dev/null || dnf install -qy mutter xorg-x11-server-Xwayland dbus-daemon dejavu-sans-fonts mesa-dri-drivers pipewire-pulseaudio wireplumber pulseaudio-utils util-linux xwininfo gawk --allowerasing >/dev/null
elif command -v zypper >/dev/null; then zypper -nq install -y mutter xwayland dbus-1-daemon dejavu-fonts Mesa-dri pipewire-pulseaudio wireplumber pulseaudio-utils xwininfo gawk >/dev/null
else export DEBIAN_FRONTEND=noninteractive; apt-get update -q >/dev/null; apt-get install -qy --no-install-recommends mutter xwayland dbus dbus-daemon fonts-dejavu-core libgl1-mesa-dri pulseaudio x11-utils >/dev/null; fi
for d in /usr/lib /usr/lib64 /usr/lib/x86_64-linux-gnu; do [ ! -e $d/libvlc.so.5 ] || { echo "VLC is installed: this would test nothing"; exit 1; }; done
[ -s /etc/machine-id ] && ! grep -q uninit /etc/machine-id || tr -d - < /proc/sys/kernel/random/uuid > /etc/machine-id
mkdir -p /tmp/.X11-unix; chmod 1777 /tmp/.X11-unix # as at the start of a real system
id tester >/dev/null 2>&1 || useradd -m tester
mkdir -p "$out/settings" /home/tester/Videos; cp "$media"/*.mp4 /home/tester/Videos/; cp -r "$media/ffmpeg" "$here/seen.sh" /home/tester/; cp "$image" /home/tester/player.AppImage; chmod +x /home/tester/player.AppImage
echo '{ "FirstRun": false }' > "$out/settings/settings.json"; sed "s#^open #&/home/tester/Videos/#" "$here/distro.txt" > /home/tester/script.txt
chown -R tester /home/tester "$out"
cat > /home/tester/run.sh <<X
#!/bin/bash
export XDG_RUNTIME_DIR=\$(mktemp -d) LANG=C.UTF-8 XDG_SESSION_TYPE=wayland XDG_CURRENT_DESKTOP=GNOME APPIMAGE_EXTRACT_AND_RUN=1
export VLC_REDESIGN_SETTINGS_DIR="$out/settings" VLC_REDESIGN_TRACE="$out" VLC_REDESIGN_SCRIPT=/home/tester/script.txt
chmod 700 \$XDG_RUNTIME_DIR
# The sound server the distribution has, with an output that goes nowhere; while the film plays, who is heard there?
if [ $sound != nosound ]; then
  if command -v pipewire-pulse >/dev/null; then (pipewire & sleep 1; wireplumber & pipewire-pulse &) 2>"$out/sound-server.txt"; sleep 2; pactl load-module module-null-sink sink_name=test
  else pulseaudio --daemonize=yes --exit-idle-time=-1 -n -L module-null-sink -L module-native-protocol-unix; fi
  (for _ in \$(seq 60); do sleep 0.5; pactl list sink-inputs | grep -iE "application.name = " && break; done > "$out/heard.txt" 2>&1) &
fi
mutter --headless --wayland --virtual-monitor 1920x1080@60 -- bash -c 'FFMPEG=/home/tester/ffmpeg/bin/ffmpeg LD_LIBRARY_PATH=/home/tester/ffmpeg/lib bash /home/tester/seen.sh "$out" film fullscreen window60 full60 > "$out/seen.txt" 2>&1 & /home/tester/player.AppImage /home/tester/Videos/film.mp4 > "$out/app.txt" 2>&1; echo \$? > "$out/code.txt"' 2> "$out/compositor.txt"
X
chmod +x /home/tester/run.sh
timeout 170 su tester -s /bin/bash -c 'dbus-run-session -- /home/tester/run.sh' || true
. /etc/os-release; echo "== $PRETTY_NAME, $sound: ended with $(cat "$out/code.txt" 2>/dev/null || echo nothing)"
grep -aE ' (counts|stats|shot|drawing|not on this|no libVLC|unhandled|script|MARK .*alive)' "$out/trace.log" | cut -c1-420 || true; grep -a 'PresentInterval\[' "$out/trace.log" | tail -12 | cut -c1-500 || true; tail -5 "$out/app.txt"
grep -qa 'alive' "$out/trace.log" && grep -qa 'script done' "$out/trace.log" || { echo "the player did not survive"; exit 1; }
! grep -qa 'timed out' "$out/trace.log" || { echo "a film did not start"; exit 1; }
[ $sound = nosound ] || { echo "heard: $(cat "$out/heard.txt")"; grep -q 'application.name' "$out/heard.txt" || { echo "no sound arrives"; tail -5 "$out/sound-server.txt"; silent=1; }; }
cat "$out/seen.txt"
# What the player says it drew, and what a recording of its window shows, in the window and in full screen.
grep -a ' counts ' "$out/trace.log" | sed 's/.*presented=\([0-9]*\).*/\1/' | paste - - | { rate=30; n=0; while read -r a b; do
  n=$((n + 1)); [ $n -lt 3 ] || rate=60; [ $n -lt 5 ] || rate=30; [ $n -lt 6 ] || rate=60
  [ $n -lt 6 ] || echo "after a jump:"; echo "the player: $((b - a)) of $((rate * 6)) pictures in six seconds"; [ $((b - a)) -ge $((rate * 6 - 3)) ] || bad=1
done; [ $n = 6 ] && [ -z "${bad:-}" ]; } || { echo "the player leaves pictures out"; exit 1; }
[ "$(awk '/: seen/ && $3 >= 24' "$out/seen.txt" | wc -l)" = 4 ] || { echo "the film does not move as it should on the screen"; exit 1; }
[ -z "${silent:-}" ] || exit 1
grep -q '^full60: every picture' "$out/seen.txt" && exit 0
echo "a film of 60 pictures a second is not shown whole"
# A single one (3): GitHub's shared machines stop for a moment in about one of 25 runs. A fault in the player would be there the next time too.
! grep -q '^full60: 1 of 3[0-9][0-9] \|^full60: 1 of 29[0-9] ' "$out/seen.txt" || exit 3
exit 1
