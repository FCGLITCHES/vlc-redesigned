#!/usr/bin/env bash
# Packs a published player as an app in a .dmg, with libVLC taken from the official VLC for macOS.
#   pack-macos.sh VERSION arm64|x86_64 PUBLISHED_FOLDER FFMPEG_FOLDER OUT_FOLDER
set -euo pipefail
version=$1; arch=$2; app=$(cd "$3" && pwd); ffmpeg=$(cd "$4" && pwd); mkdir -p "$5"; out=$(cd "$5" && pwd)
here=$(cd "$(dirname "$0")" && pwd); repo=$(cd "$here/../.." && pwd)
vlc=3.0.24
case $arch in
  arm64) file=vlc-$vlc-arm64.dmg; sum=64a89d93cdd30b0e97131743e246373db82d6826ea882d265d46d74b136da2b7 ;;
  x86_64) file=vlc-$vlc-intel64.dmg; sum=1ef6c903e2dc026d4e58ddf7b2a9ed0eb6f8caf80a9a9f46f96490340b962707 ;;
  *) echo "unknown architecture $arch"; exit 1 ;;
esac
work=$(mktemp -d); mount="$work/vlc"; mkdir "$mount"
trap 'hdiutil detach "$mount" -quiet 2>/dev/null || true; rm -rf "$work"' EXIT
curl -fsSLo "$work/$file" "https://get.videolan.org/vlc/$vlc/macosx/$file"
echo "$sum  $work/$file" | shasum -a 256 -c -
hdiutil attach "$work/$file" -readonly -nobrowse -noautoopen -mountpoint "$mount" -quiet

bundle="$work/dmg/VLC Redesigned.app"; inside="$bundle/Contents"
mkdir -p "$inside/MacOS" "$inside/Resources" "$inside/Frameworks/libvlc"
cp -R "$app/." "$inside/MacOS/"; find "$inside/MacOS" -name '*.pdb' -delete
cp "$ffmpeg"/*.dylib "$inside/MacOS/"
# As they are, with their dates: the plugin cache in there stays valid and their signatures too.
ditto "$mount/VLC.app/Contents/MacOS/lib" "$inside/Frameworks/libvlc/lib"
ditto "$mount/VLC.app/Contents/MacOS/plugins" "$inside/Frameworks/libvlc/plugins"
sed "s/@VERSION@/$version/g" "$here/Info.plist" > "$inside/Info.plist"
plutil -lint "$inside/Info.plist"
cp "$here/app.icns" "$inside/Resources/"
cp "$repo/LICENSE" "$repo/THIRD-PARTY.md" "$inside/Resources/"; cp -R "$repo/LICENSES" "$inside/Resources/"

# libVLC's plugins and the FFmpeg libraries look for each other along the program's search path, as in VLC itself.
exe="$inside/MacOS/VlcRedesign"; chmod +x "$exe"
install_name_tool -add_rpath @executable_path/../Frameworks/libvlc/lib -add_rpath @executable_path "$exe"
# Signed for this machine only ("-"): Apple's notarisation needs a developer account.
# .NET's own signatures come off first: codesign stops at one whose two dates are minutes apart.
find "$inside/MacOS" -type f \( -name '*.dylib' -o -perm -u+x \) -print0 | while IFS= read -r -d '' f; do
  # Not the program itself: signing that signs the whole app, which comes last.
  [ "$f" != "$exe" ] || continue
  file -b "$f" | grep -q Mach-O || continue
  codesign --remove-signature "$f"
  codesign --force --timestamp=none --sign - "$f"
done
codesign --force --deep --timestamp=none --sign - --entitlements "$here/macos.entitlements" "$bundle"
codesign --verify --verbose "$bundle"

ln -s /Applications "$work/dmg/Applications"
hdiutil create -volname "VLC Redesigned" -srcfolder "$work/dmg" -format ULFO -ov -quiet "$out/vlc-redesigned-$version-macos-$arch.dmg"