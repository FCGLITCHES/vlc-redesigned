#!/usr/bin/env bash
# Mac: how many of 720 ticks pass without a free picture buffer when a program does nothing but fill a window? Prints the number.
# The service's Macs are virtual, have no graphics card and miss some by themselves; the player can't be held to more than they can do.
c=out/Control.app/Contents
if [ ! -x $c/MacOS/Control ]; then
  mkdir -p $c/MacOS; swiftc -swift-version 5 -O "$(dirname "$0")/control.swift" -o $c/MacOS/Control >&2 || { echo 0; exit; }
  for v in "CFBundleExecutable string Control" "CFBundleIdentifier string test.control" "CFBundlePackageType string APPL" "NSHighResolutionCapable bool true"; do /usr/libexec/PlistBuddy -c "Add $v" $c/Info.plist >/dev/null; done
  codesign -s - -f out/Control.app 2>/dev/null
fi
rm -f /tmp/control.txt; open -n -a "$PWD/out/Control.app" --args /tmp/control.txt upload
for _ in $(seq 60); do [ -e /tmp/control.txt ] && break; sleep 0.5; done; pkill -x Control
cat /tmp/control.txt >&2; n=$(sed -n 's/.*noBuffer=\([0-9]*\).*/\1/p' /tmp/control.txt 2>/dev/null); echo "${n:-0}"
