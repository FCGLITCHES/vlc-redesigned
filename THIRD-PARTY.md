# What this is built on

The source code in this repository is licensed under the [LGPL, version 2.1 or later](LICENSE).

The **Windows download** also contains the FFmpeg libraries listed below, in a build licensed under GPL-3.0. That makes the
download as a whole subject to the [GPL, version 3](LICENSES/GPL-3.0.txt). Its complete source is this repository plus the
projects linked here.

| Part | Used for | Licence |
|---|---|---|
| [VLC Redesign (Community)](https://www.figma.com/community/file/1691465999134370980) by [Juxtopposed](https://www.youtube.com/@juxtopposed) | The interface design and most icons, adapted to WPF and Compose; some icons were changed or added | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) |
| [libVLC 3.0.24](https://code.videolan.org/videolan/vlc) ([NuGet](https://www.nuget.org/packages/VideoLAN.LibVLC.Windows/3.0.24)) | Playback on Windows. Changed: two wrong BT.2020 numbers, the HDR to SDR curve and the range of RGB video in `libdirect3d11_plugin.dll`, see `src/VlcRedesign/LibVlcColour.targets`. Added: our own plugins `libdeepcolour`, `libcpudraw` and `libcardadjust`, sources in `src/libvlc-deepcolour`, `src/libvlc-cpudraw` and `src/libvlc-cardadjust` | LGPL-2.1-or-later |
| [LibVLCSharp](https://code.videolan.org/videolan/LibVLCSharp) | libVLC from .NET | LGPL-2.1-or-later |
| [FFmpeg 7.0](https://ffmpeg.org/) through [Sdcb.FFmpeg](https://github.com/sdcb/Sdcb.FFmpeg) | Reverse playback, previews, tags | GPL-3.0 (this build) |
| [SharpVectors](https://github.com/ElinamLLC/SharpVectors) | Drawing the SVG icons | BSD-3-Clause |
| [.NET 9](https://github.com/dotnet/runtime) and WPF | The Windows app | MIT |
| [.NET 10](https://github.com/dotnet/runtime) | The Linux and macOS app | MIT |
| [Avalonia 12](https://github.com/AvaloniaUI/Avalonia), with [SkiaSharp](https://github.com/mono/SkiaSharp), HarfBuzzSharp and [Tmds.DBus](https://github.com/tmds/Tmds.DBus) | The interface and media keys of the Linux and macOS app | MIT |
| [VLC 3.0.24 for macOS](https://www.videolan.org/vlc/download-macosx.html) | libVLC and its plugins, taken from the official download | GPL-2.0-or-later |
| [FFmpeg 7.1](https://ffmpeg.org/), built by [BtbN](https://github.com/BtbN/FFmpeg-Builds) for Linux and by `installer/desktop/build-ffmpeg-macos.sh` for macOS | Reverse playback, previews, waveform | LGPL-2.1-or-later (Linux: with LGPL-3.0 parts) |
| [libVLC 3.0](https://code.videolan.org/videolan/vlc) with its plugins, FFmpeg 5.1 and the libraries they need, from [Debian 12](https://packages.debian.org/bookworm/vlc) | Playback in the Linux AppImage. Exact versions and licences are in its `usr/lib/vlc-redesigned/libvlc` folder; the sources are at [Debian](https://snapshot.debian.org/) | GPL-2.0-or-later |
| [AndroidX Media3](https://github.com/androidx/media) and Jetpack Compose | The Android app | Apache-2.0 |
| [Inter](https://rsms.me/inter/) | Typeface | [SIL OFL 1.1](LICENSES/Inter-OFL.txt) |

Online services, used only when you ask for them: [OpenSubtitles](https://www.opensubtitles.org/), [LRCLIB](https://lrclib.net/) and the GitHub releases API.

## In the screenshots and the trailer

Big Buck Bunny, Tears of Steel, Sprite Fright, Coffee Run and Caminandes © [Blender Foundation / Blender Studio](https://studio.blender.org/films/), CC BY.
Music by [Kevin MacLeod](https://incompetech.com/), CC BY 4.0. Album covers, TV channels and the song "Paper Boats" were made up for the pictures.

*VLC*, *VLC media player* and the cone are trademarks of [VideoLAN](https://www.videolan.org/). This project isn't made, endorsed or supported by VideoLAN or by Juxtopposed.
