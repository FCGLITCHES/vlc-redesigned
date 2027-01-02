#!/usr/bin/env bash
# Opens a folder as someone new would: the button, then "Open" in the desktop's own window, and the film in it plays.
#   picker.sh DEB FILM OUT_FOLDER      as root in an Ubuntu container
set -eu
deb=$(readlink -f "$1"); film=$(readlink -f "$2"); mkdir -p "$3"; out=$(readlink -f "$3"); export DEBIAN_FRONTEND=noninteractive
apt-get update -q >/dev/null
apt-get install -qy --no-install-recommends "$deb" xvfb xauth openbox dbus-x11 xdotool imagemagick xdg-desktop-portal xdg-desktop-portal-gtk fonts-dejavu-core >/dev/null
useradd -m tester
cat > /opt/one.sh <<'X'
#!/bin/bash
# one.sh FILM OUT WHERE_OPEN_IS
export HOME=$(mktemp -d) XDG_RUNTIME_DIR=$(mktemp -d) XDG_CURRENT_DESKTOP=GNOME VLC_REDESIGN_SETTINGS_DIR=$2/settings VLC_REDESIGN_TRACE=$2 VLC_REDESIGN_LIBVLCOPTS=--aout=adummy
mkdir -p "$HOME/Videos/Trip/Day 1" "$2/settings"; cp "$1" "$HOME/Videos/Trip/Day 1/A Film.mp4"; echo '{ "FirstRun": false }' > "$2/settings/settings.json"
openbox & sleep 1; vlc-redesigned > "$2/app.txt" 2>&1 & sleep 8
xdotool mousemove 640 300 click 1; sleep 0.5; xdotool key ctrl+f; sleep 6; import -window root "$2/window.png"
xdotool mousemove ${3% *} ${3#* } click 1; sleep 6; import -window root "$2/after.png"; xdotool key ctrl+q; sleep 2
X
bad=0
# With the desktop's file window service, and with GTK alone.
for way in "portal|dbus-run-session --|1143 778" "gtk|env -u DBUS_SESSION_BUS_ADDRESS|1053 770"; do
  IFS='|' read -r name with where <<< "$way"; mkdir -p "$out/$name"; chown tester "$out/$name"
  timeout 90 su tester -c "xvfb-run -a -s '-screen 0 1280x800x24' $with bash /opt/one.sh '$film' '$out/$name' '$where'" > "$out/$name/desktop.txt" 2>&1 || true
  if grep -q 'first picture drawn' "$out/$name/trace.log"; then echo "$name: the film in the folder plays"; else echo "$name: nothing plays"; tail -n 15 "$out/$name/trace.log"; bad=1; fi
done
exit $bad
