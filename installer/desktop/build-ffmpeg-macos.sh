#!/usr/bin/env bash
# The FFmpeg 7 libraries the player reads files with (reverse playback, waveform, previews, tags): decoding only, LGPL.
#   build-ffmpeg-macos.sh arm64|x86_64 OUT_FOLDER
set -euo pipefail
arch=$1; mkdir -p "$2"; out=$(cd "$2" && pwd)
version=7.1.6; sum=d1406dea139dba8b99409d78222272fe25fe30cc5dad7e11c70874f45e4ed17f
work=$(mktemp -d); trap 'rm -rf "$work"' EXIT; cd "$work"
curl -fsSLo ffmpeg.tar.xz "https://ffmpeg.org/releases/ffmpeg-$version.tar.xz"
echo "$sum  ffmpeg.tar.xz" | shasum -a 256 -c -
tar xf ffmpeg.tar.xz; cd "ffmpeg-$version"
cross=(); [ "$arch" = "$(uname -m)" ] || cross=(--enable-cross-compile --target-os=darwin)
if [ "$arch" = x86_64 ] && ! command -v nasm >/dev/null; then brew install -q nasm; fi
./configure --prefix="$work/done" --arch="$arch" --cc="clang -arch $arch" ${cross[@]+"${cross[@]}"} \
  --extra-cflags="-mmacosx-version-min=14.0" --extra-ldflags="-mmacosx-version-min=14.0" --install-name-dir=@rpath \
  --enable-shared --disable-static --disable-programs --disable-doc --disable-debug --disable-avdevice --disable-avfilter \
  --disable-network --disable-encoders --disable-muxers --disable-autodetect --enable-zlib || { tail -40 ffbuild/config.log; exit 1; }
make -j"$(sysctl -n hw.ncpu)" >/dev/null; make install >/dev/null
# One file each, under the name the others ask for.
for lib in avutil.59 swresample.5 swscale.8 avcodec.61 avformat.61; do cp -L "$work/done/lib/lib$lib.dylib" "$out/"; done
ls -l "$out"