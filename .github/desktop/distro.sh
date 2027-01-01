#!/usr/bin/env bash
# The AppImage as someone on this distribution meets it: no VLC installed, GNOME's compositor on Wayland, a sound server or none.
#   distro.sh APPIMAGE MEDIA_FOLDER OUT_FOLDER [nosound]      as root in a container
set -eu
image=$(readlink -f "$1"); media=$(readlink -f "$2"); mkdir -p "$3"; out=$(readlink -f "$3"); sound=${4:-sound}; here=$(readlink -f "$(dirname "$0")")
if command -v pacman >/dev/null; then pacman -Syu --noconfirm --needed mutter xorg-xwayland dbus ttf-dejavu mesa pulseaudio >/dev/null
elif command -v dnf >/dev/null; then dnf install -qy mutter xorg-x11-server-Xwayland dbus-daemon dejavu-sans-fonts mesa-dri-drivers pulseaudio --allowerasing >/dev/null
elif command -v zypper >/dev/null; then zypper -nq install -y mutter xwayland dbus-1-daemon dejavu-fonts Mesa-dri pulseaudio >/dev/null
else export DEBIAN_FRONTEND=noninteractive; apt-get update -q >/dev/null; apt-get install -qy --no-install-recommends mutter xwayland dbus dbus-daemon fonts-dejavu-core libgl1-mesa-dri pulseaudio >/dev/null; fi
for d in /usr/lib /usr/lib64 /usr/lib/x86_64-linux-gnu; do [ ! -e $d/libvlc.so.5 ] || { echo "VLC is installed: this would test nothing"; exit 1; }; done
[ -s /etc/machine-id ] && ! grep -q uninit /etc/machine-id || tr -d - < /proc/sys/kernel/random/uuid > /etc/machine-id
id tester >/dev/null 2>&1 || useradd -m tester
mkdir -p "$out/settings" /home/tester/Videos; cp "$media"/* /home/tester/Videos/; cp "$image" /home/tester/player.AppImage; chmod +x /home/tester/player.AppImage
echo '{ "FirstRun": false }' > "$out/settings/settings.json"; sed "s#^open #&/home/tester/Videos/#" "$here/distro.txt" > /home/tester/script.txt
chown -R tester /home/tester "$out"
cat > /home/tester/run.sh <<X
#!/bin/bash
export XDG_RUNTIME_DIR=\$(mktemp -d) LANG=C.UTF-8 XDG_SESSION_TYPE=wayland XDG_CURRENT_DESKTOP=GNOME APPIMAGE_EXTRACT_AND_RUN=1
export VLC_REDESIGN_SETTINGS_DIR="$out/settings" VLC_REDESIGN_TRACE="$out" VLC_REDESIGN_SCRIPT=/home/tester/script.txt
chmod 700 \$XDG_RUNTIME_DIR
[ $sound = nosound ] || { pulseaudio --daemonize=yes --exit-idle-time=-1 -n -L "module-null-sink" -L "module-native-protocol-unix" 2>/dev/null; }
mutter --headless --wayland --virtual-monitor 1920x1080@60 -- bash -c '/home/tester/player.AppImage /home/tester/Videos/film.mp4 > "$out/app.txt" 2>&1; echo \$? > "$out/code.txt"' 2> "$out/compositor.txt"
X
chmod +x /home/tester/run.sh
timeout 120 su tester -s /bin/bash -c 'dbus-run-session -- /home/tester/run.sh' || true
. /etc/os-release; echo "== $PRETTY_NAME, $sound: ended with $(cat "$out/code.txt" 2>/dev/null || echo nothing)"
grep -aE ' (counts|stats|shot|drawing|not on this|no libVLC|unhandled|script|MARK .*alive)' "$out/trace.log" | cut -c1-420 || true; tail -5 "$out/app.txt"
grep -qa 'alive' "$out/trace.log" && grep -qa 'script done' "$out/trace.log" || { echo "the player did not survive"; exit 1; }
! grep -qa 'timed out' "$out/trace.log" || { echo "a film did not start"; exit 1; }
# Four counts: two around five seconds in the window, two around five seconds in full screen.
grep -a ' counts ' "$out/trace.log" | sed 's/.*presented=\([0-9]*\).*/\1/' | paste - - | while read -r a b; do
  echo "$(( (b - a) / 5 )) of 30 pictures a second"; [ $(( b - a )) -ge 120 ] || exit 1
done
