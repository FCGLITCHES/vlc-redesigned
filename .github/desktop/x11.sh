#!/usr/bin/env bash
# The player on a desktop with X11 (Xorg), as Debian has with Xfce, MATE and others: does a film move on the screen?
#   x11.sh PACKAGE(.deb or .AppImage) MEDIA_FOLDER OUT_FOLDER WINDOW_MANAGER      as root in a container of Debian or Ubuntu
# The .deb brings the distribution's own libVLC with it.
set -eu
package=$(readlink -f "$1"); media=$(readlink -f "$2"); mkdir -p "$3"; out=$(readlink -f "$3"); wm=$4; here=$(readlink -f "$(dirname "$0")")
export DEBIAN_FRONTEND=noninteractive; apt-get update -q >/dev/null
apt-get install -qy --no-install-recommends xserver-xorg-core xserver-xorg-video-dummy "$wm" x11-utils dbus dbus-daemon fonts-dejavu-core libgl1-mesa-dri libglx-mesa0 libgl1 pulseaudio >/dev/null
case $package in
  *.deb) cp "$package" /tmp/player.deb; apt-get install -qy --no-install-recommends /tmp/player.deb >/dev/null; player=/usr/lib/vlc-redesigned/VlcRedesign;;
  *) cp "$package" /opt/player.AppImage; chmod +x /opt/player.AppImage; player=/opt/player.AppImage;;
esac
id tester >/dev/null 2>&1 || useradd -m tester
mkdir -p /tmp/.X11-unix "$out/settings"; chmod 1777 /tmp/.X11-unix; cp "$media"/*.mp4 /home/tester/; cp -r "$media/ffmpeg" "$here/seen.sh" /home/tester/
echo '{ "FirstRun": false, "TelemetryDeviceShown": true }' > "$out/settings/settings.json"; sed "s#^open #&/home/tester/#" "$here/x11.txt" > /home/tester/script.txt
cat > /home/tester/screen.conf <<X
Section "Device"
  Identifier "card"
  Driver "dummy"
  VideoRam 256000
EndSection
Section "Monitor"
  Identifier "monitor"
  HorizSync 5.0-1000.0
  VertRefresh 5.0-200.0
  Modeline "1920x1080" 148.50 1920 2008 2052 2200 1080 1084 1089 1125 +hsync +vsync
EndSection
Section "Screen"
  Identifier "screen"
  Device "card"
  Monitor "monitor"
  DefaultDepth 24
  SubSection "Display"
    Depth 24
    Modes "1920x1080"
    Virtual 1920 1080
  EndSubSection
EndSection
X
cat > /home/tester/run.sh <<X
export XDG_RUNTIME_DIR=\$(mktemp -d) LANG=C.UTF-8 XDG_SESSION_TYPE=x11 DISPLAY=:7 APPIMAGE_EXTRACT_AND_RUN=1
export VLC_REDESIGN_SETTINGS_DIR="$out/settings" VLC_REDESIGN_TRACE="$out" VLC_REDESIGN_SCRIPT=/home/tester/script.txt
/usr/lib/xorg/Xorg :7 -config /home/tester/screen.conf -noreset -nolisten tcp -logfile "$out/xorg.txt" >/dev/null 2>&1 &
for _ in \$(seq 40); do xdpyinfo >/dev/null 2>&1 && break; sleep 0.25; done
xdpyinfo >/dev/null || { tail -20 "$out/xorg.txt"; exit 1; }
pulseaudio --daemonize=yes --exit-idle-time=-1 -n -L module-null-sink -L module-native-protocol-unix
$wm >"$out/wm.txt" 2>&1 & sleep 2
FFMPEG=/home/tester/ffmpeg/bin/ffmpeg LD_LIBRARY_PATH=/home/tester/ffmpeg/lib bash /home/tester/seen.sh "$out" film fullscreen window60 > "$out/seen.txt" 2>&1 & eyes=\$!
timeout 100 $player /home/tester/film.mp4 > "$out/app.txt" 2>&1; echo "the player ended with \$?"; timeout 20 tail --pid=\$eyes -f /dev/null
X
chown -R tester /home/tester "$out"
su tester -s /bin/bash -c 'dbus-run-session -- bash /home/tester/run.sh' || true
. /etc/os-release; echo "== $PRETTY_NAME, Xorg, $wm, $(basename "$package")"
grep -aE ' (counts|stats|drawing|no libVLC|unhandled|script)' "$out/trace.log" | cut -c1-300 || true; tail -5 "$out/app.txt"; cat "$out/seen.txt"
grep -qa 'script done' "$out/trace.log" || { echo "the player did not survive"; exit 1; }
! grep -qa 'timed out' "$out/trace.log" || { echo "a film did not start"; exit 1; }
[ "$(awk '/^(film|fullscreen): seen/ && $3 >= 24 || /^window60: seen/ && $3 >= 48' "$out/seen.txt" | wc -l)" = 3 ] || { echo "the film does not move as it should on the screen"; exit 1; }
