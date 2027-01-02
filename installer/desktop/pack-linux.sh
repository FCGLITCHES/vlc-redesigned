#!/usr/bin/env bash
# Packs a published player as a .deb, which uses the system's libVLC, and an AppImage, which brings its own.
#   pack-linux.sh VERSION PUBLISHED_FOLDER OUT_FOLDER [APPIMAGETOOL RUNTIME LIBVLC_FOLDER]      (the last from bundle-libvlc.sh)
set -euo pipefail
version=$1; app=$(cd "$2" && pwd); mkdir -p "$3"; out=$(cd "$3" && pwd); tool=${4:-}; runtime=${5:-}; libvlc=${6:-}
here=$(cd "$(dirname "$0")" && pwd); repo=$(cd "$here/../.." && pwd)
work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
umask 022

tree() { # the /usr both packages have
  mkdir -p "$1/usr/lib/vlc-redesigned" "$1/usr/bin" "$1/usr/share/applications" "$1/usr/share/doc/vlc-redesigned" \
    "$1/usr/share/icons/hicolor/256x256/apps" "$1/usr/share/icons/hicolor/scalable/apps"
  cp -a "$app/." "$1/usr/lib/vlc-redesigned/"
  find "$1/usr/lib/vlc-redesigned" -name '*.pdb' -delete
  find "$1/usr/lib/vlc-redesigned" -type f -exec chmod 644 {} +
  chmod 755 "$1/usr/lib/vlc-redesigned/VlcRedesign"
  ln -s ../lib/vlc-redesigned/VlcRedesign "$1/usr/bin/vlc-redesigned"
  cp "$here/vlc-redesigned.desktop" "$1/usr/share/applications/"
  cp "$here/vlc-redesigned.png" "$1/usr/share/icons/hicolor/256x256/apps/"
  cp "$repo/src/VlcRedesign/Assets/Icons/logo.svg" "$1/usr/share/icons/hicolor/scalable/apps/vlc-redesigned.svg"
  cp "$repo/LICENSE" "$repo/THIRD-PARTY.md" "$1/usr/share/doc/vlc-redesigned/"
  cp -r "$repo/LICENSES" "$1/usr/share/doc/vlc-redesigned/"
  chmod -R u=rwX,go=rX "$1/usr"
}

deb="$work/deb"; tree "$deb"; mkdir "$deb/DEBIAN"
cp "$repo/LICENSE" "$deb/usr/share/doc/vlc-redesigned/copyright"
cat > "$deb/DEBIAN/control" <<END
Package: vlc-redesigned
Version: $version
Architecture: amd64
Maintainer: FCGLITCHES <114288036+FCGLITCHES@users.noreply.github.com>
Installed-Size: $(du -sk "$deb/usr" | cut -f1)
Section: video
Priority: optional
Homepage: https://github.com/FCGLITCHES/vlc-redesigned
Depends: libc6 (>= 2.31), libstdc++6, zlib1g, libvlc5 (>= 3.0.16), vlc-plugin-base, vlc-plugin-video-output, libx11-6, libice6, libsm6, libxcursor1, libxi6, libxrandr2, libfontconfig1, libicu78 | libicu77 | libicu76 | libicu74 | libicu72 | libicu71 | libicu70 | libicu67
Recommends: vlc-plugin-access-extra, xdg-utils, xdg-user-dirs
Description: Media player with a redesigned interface, on libVLC
 Plays films, music, streams and live TV with libVLC, in the interface of the
 VLC Redesign concept. Unofficial: not made or supported by VideoLAN.
END
dpkg-deb --root-owner-group -Zxz --build "$deb" "$out/vlc-redesigned_${version}_amd64.deb"

[ -n "$tool" ] || exit 0
[ -d "$libvlc/plugins" ] || { echo "the AppImage needs libVLC: $libvlc"; exit 1; }
dir="$work/AppDir"; tree "$dir"
cp -a "$libvlc" "$dir/usr/lib/vlc-redesigned/libvlc"
cp "$here/vlc-redesigned.desktop" "$here/vlc-redesigned.png" "$dir/"
ln -s vlc-redesigned.png "$dir/.DirIcon"
cat > "$dir/AppRun" <<'END'
#!/bin/sh
here=$(dirname "$(readlink -f "$0")")
# .NET stops without the ICU libraries; texts then sort by plain character order.
ls /usr/lib*/libicuuc.so.* /usr/lib/*/libicuuc.so.* /lib/*/libicuuc.so.* >/dev/null 2>&1 || export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
exec "$here/usr/lib/vlc-redesigned/VlcRedesign" "$@"
END
chmod 755 "$dir/AppRun"
chmod +x "$tool"
ARCH=x86_64 "$tool" --appimage-extract-and-run --no-appstream ${runtime:+--runtime-file "$runtime"} "$dir" "$out/vlc-redesigned-$version-x86_64.AppImage"