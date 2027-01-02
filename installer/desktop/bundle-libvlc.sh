#!/usr/bin/env bash
# Collects libVLC, its plugins and every library they need, so the AppImage plays films on a system without VLC.
# Run as root inside Debian 12: its C library (2.36) is older than that of the distributions the AppImage is for.
#   bundle-libvlc.sh OUT_FOLDER
set -euo pipefail
mkdir -p "$1"; out=$(cd "$1" && pwd); rm -rf "${out:?}"/*
export DEBIAN_FRONTEND=noninteractive
apt-get update -q
apt-get install -qy --no-install-recommends libvlc5 libvlc-bin vlc-plugin-base vlc-plugin-access-extra vlc-plugin-video-output patchelf file binutils \
  libice6 libsm6 libuuid1 libxrandr2 libxi6 libxcursor1 libxrender1 libxfixes3 >/dev/null
lib=/usr/lib/x86_64-linux-gnu
mkdir -p "$out/plugins" "$out/deps" "$out/fallback/window"
cp -L $lib/libvlc.so.5 $lib/libvlccore.so.9 "$out/"
cp -r $lib/vlc/plugins/. "$out/plugins/"
# The player draws the picture itself: windows, desktop integration and capture of the screen stay out.
cd "$out/plugins"
rm -rf gui control plugins.dat notify visualization
find video_output -type f ! -name 'libvmem_plugin.so' ! -name 'libvdummy_plugin.so' -delete
# vaapi/ and vdpau/ stay: without them the pictures a graphics card decodes cannot be fetched, and the processor does it all.
rm -f vdpau/libvdpau_display_plugin.so
find . -name 'libxcb_*' -delete; find . -name 'libsd_journal*' -delete; find . -type d -empty -delete
cd "$out"

# These belong to the running system (graphics driver, display, sound server, C library); a copy of another age would not fit.
system='^(ld-linux.*|libc|libm|libdl|libpthread|librt|libresolv|libutil|libnsl|libgcc_s|libstdc\+\+|libGL|libEGL|libGLX|libGLdispatch|libOpenGL|libgbm|libX11|libX11-xcb|libxcb|libXext|libfontconfig|libfreetype|libexpat|libz|libudev)\.so'
# The system's copy is used where there is one, and this one where there is none (see LibVlcLoader).
spare='^(libva|libva-.*|libvdpau|libdrm|libasound|libpulse.*|libdbus-1|libsystemd|libxcb-.*|libXfixes|libXau|libXdmcp|libwayland-.*|libOpenCL)\.so'
find . -name '*.so*' -type f -exec env LD_LIBRARY_PATH="$out" ldd {} + 2>/dev/null | awk '$2 == "=>" && $3 ~ /^\// {print $1, $3}' | sort -u | while read -r name path; do
  [[ $name =~ ^libvlc(core)?\.so || $name =~ $system ]] && continue
  if [[ $name =~ $spare ]]; then cp -L "$path" "$out/fallback/$name"; else cp -L "$path" "$out/deps/$name"; fi
done
missing=$(find . -name '*.so*' -type f -exec env LD_LIBRARY_PATH="$out" ldd {} + 2>/dev/null | grep 'not found' | sort -u || true)
[ -z "$missing" ] || { echo "$missing"; exit 1; }
find plugins -name '*.so' -exec patchelf --set-rpath '$ORIGIN/../../deps:$ORIGIN/../..' {} +
# Not for libVLC: the window toolkit asks for these by name, and a system with Wayland alone may lack them.
for l in libICE.so.6 libSM.so.6 libuuid.so.1 libXrandr.so.2 libXi.so.6 libXcursor.so.1 libXrender.so.1 libXfixes.so.3 libbsd.so.0 libmd.so.0; do cp -L $lib/$l fallback/window/; done
# They must do with each other and with what every system with windows has.
alone=$(for f in fallback/window/*; do objdump -p "$f" | awk '/NEEDED/ {print $2}'; done | sort -u | while read -r n; do [ -e "fallback/window/$n" ] || [[ $n =~ $system ]] || echo "$n"; done)
[ -z "$alone" ] || { echo "the window libraries also need: $alone"; exit 1; }
find deps fallback -type f -exec patchelf --set-rpath '$ORIGIN' {} +
patchelf --set-rpath '$ORIGIN:$ORIGIN/deps' libvlc.so.5 libvlccore.so.9
# Every library must be one brought along or the system's: what is only on the machine this runs on would be missing later.
strays=$(find . -name '*.so*' -type f -exec objdump -p {} + 2>/dev/null | awk '/NEEDED/ {print $2}' | sort -u | while read -r n; do
  [ -e "$n" ] || [ -e "deps/$n" ] || [ -e "fallback/$n" ] || [ -e "fallback/window/$n" ] || [[ $n =~ $system ]] || echo "$n"; done)
[ -z "$strays" ] || { echo "left out: $strays"; exit 1; }
chmod -R u=rwX,go=rX .
# Without this list every start would open all plugins. It holds their dates, which the image keeps.
$lib/vlc/vlc-cache-gen "$out/plugins"
dpkg-query -W -f '${Package} ${Version}\n' libvlc5 libavcodec59 > VERSIONS
for p in $(dpkg-query -W -f '${Package}\n' libvlc5 vlc-plugin-base vlc-plugin-video-output libavcodec59); do mkdir -p "licenses/$p"; cp -L "/usr/share/doc/$p/copyright" "licenses/$p/"; done
for f in deps/libvlc_pulse.so.0 plugins/codec/libavcodec_plugin.so plugins/codec/libvaapi_drm_plugin.so plugins/vaapi/libvaapi_filters_plugin.so \
  plugins/vdpau/libvdpau_avcodec_plugin.so plugins/vdpau/libvdpau_chroma_plugin.so deps/libvlc_vdpau.so.0 plugins/demux/libmkv_plugin.so plugins/access/libaccess_mms_plugin.so plugins/audio_output/libpulse_plugin.so plugins/plugins.dat; do [ -e "$f" ] || { echo "not there: $f"; exit 1; }; done
cat VERSIONS; echo "needs: $(find . -type f -name '*.so*' -exec objdump -T {} + 2>/dev/null | grep -o 'GLIBC_2\.[0-9]*' | sort -uV | tail -1)"; du -sh .
