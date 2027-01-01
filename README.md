<div align="center">

<img src="docs/media/banner.webp" alt="VLC Redesigned for Windows and Android: the library in the dark and light themes, and the phone app" width="100%">

<br><br>

Plays what VLC plays, in an interface you'll want to look at.<br>
Free, open source, no ads, no account.

[![Latest release](https://img.shields.io/github/v/release/FCGLITCHES/vlc-redesigned?style=flat-square&label=release&color=D37918)](https://github.com/FCGLITCHES/vlc-redesigned/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/FCGLITCHES/vlc-redesigned/total?style=flat-square&color=D37918)](https://github.com/FCGLITCHES/vlc-redesigned/releases)
[![Build](https://img.shields.io/github/actions/workflow/status/FCGLITCHES/vlc-redesigned/build.yml?branch=main&style=flat-square&label=build)](https://github.com/FCGLITCHES/vlc-redesigned/actions/workflows/build.yml)
[![Licence](https://img.shields.io/badge/licence-LGPL--2.1--or--later-1b1b1b?style=flat-square)](LICENSE)

<table>
<tr>
<td align="center" width="50%"><b>Windows</b><br><sub>10 (1809 or later) and 11, 64-bit</sub></td>
<td align="center" width="50%"><b>Android</b><br><sub>8.0 or later</sub></td>
</tr>
<tr>
<td align="center">
<a href="https://github.com/FCGLITCHES/vlc-redesigned/releases/download/v1.1.0/vlc-redesigned-1.1.0-win64-setup.exe"><img src="https://img.shields.io/badge/Installer-D37918?style=for-the-badge" alt="Windows installer"></a><br>
<sub><a href="https://github.com/FCGLITCHES/vlc-redesigned/releases/download/v1.1.0/vlc-redesigned-1.1.0-win64.zip">portable zip</a></sub>
</td>
<td align="center">
<a href="https://github.com/FCGLITCHES/vlc-redesigned/releases/download/v1.1.0/vlc-redesigned-0.3.0-android.apk"><img src="https://img.shields.io/badge/APK-D37918?style=for-the-badge" alt="Android APK"></a><br>
<sub>not on Google Play</sub>
</td>
</tr>
</table>

[Trailer](#trailer) · [Features](#features) · [Android](#android) · [Shortcuts](#keyboard) · [Privacy](#privacy) · [Not done yet](#not-done-yet) · [Build](#build-it-yourself) · [Credits](#credits)

</div>

> [!NOTE]
> This is an unofficial project. It isn't made or endorsed by [VideoLAN](https://www.videolan.org/), whose trademarks *VLC* and the cone are.
> The official player is at [videolan.org](https://www.videolan.org/vlc/). Problems with this one belong [here](https://github.com/FCGLITCHES/vlc-redesigned/issues), not with them.

## Trailer

<a href="docs/media/trailer.mp4"><img src="docs/media/trailer.webp" alt="The 70-second trailer: the player, library, panels, customising and the Android app" width="100%"></a>

<sub>The real app playing openly licensed films. Click for the video with sound (70 s).</sub>

## Features

### Live TV, with a guide

<img src="docs/media/live-tv.webp" alt="Opening the Live TV page, choosing a channel and switching channels" width="100%">

Add your provider's M3U link or file, or an Xtream login. The guide fills in by itself when the list names one. Browse by group, keep favorites, and search by channel or by what's on. **Page Up** and **Page Down** change the channel, and **Backspace** goes to the last one. Links and passwords are stored encrypted. The app comes with no channels of its own.

### Subtitles that fit you

<img src="docs/media/subtitles.webp" alt="Finding subtitles online, then making them larger and moving them up during playback" width="100%">

- Find subtitles online, without an account, in the language you want.
- Make them larger or move them while you watch. Nothing reloads.
- Every line is marked on the seek bar, and pointing at the bar shows what is said there.
- Pick the same language a few times and new videos start with it.

### Your player, your layout

<img src="docs/media/customize.webp" alt="Dragging buttons between the toolbar and the box of extra buttons" width="100%">

Drag any button to any bar, or take it away. Choose from more than thirty, from frame stepping to lyrics. Pick one of nine accent colours.

### Dark, light, or the same as Windows

<table>
<tr>
<td width="50%"><img src="docs/media/panel-dark.webp" alt="The video panel in the dark theme"></td>
<td width="50%"><img src="docs/media/panel-light.webp" alt="The video panel in the light theme"></td>
</tr>
<tr>
<td><img src="docs/media/settings-dark.webp" alt="Settings in the dark theme"></td>
<td><img src="docs/media/settings-light.webp" alt="Settings in the light theme"></td>
</tr>
</table>

### Loop a part, step a frame, play it backwards

<img src="docs/media/ab-loop.webp" alt="Marking a part of a film on the seek bar and repeating it" width="100%">

Mark a start and an end and the part repeats until you stop it. Step forwards or backwards one frame at a time, play in reverse, or slow down to a quarter of the speed.

### Music too

<table>
<tr>
<td width="50%"><img src="docs/media/visualizer.webp" alt="The music visualizers"></td>
<td width="50%"><img src="docs/media/lyrics.webp" alt="Lyrics following a song"></td>
</tr>
<tr>
<td align="center"><sub>Visualizers drawn from the sound, in your accent colour</sub></td>
<td align="center"><sub>Lyrics that follow the song. Click a line to go there</sub></td>
</tr>
</table>

### And the rest

<table>
<tr>
<td width="33%" valign="top"><b>Picture</b><br>HDR10 and Dolby Vision profile 5, hardware decoding, colour, sharpness and other filters, zoom, rotate, crop</td>
<td width="33%" valign="top"><b>Sound</b><br>Equalizer, up to 200% volume, night mode, loudness levelling, headphone surround, audio delay</td>
<td width="33%" valign="top"><b>Library</b><br>Home with Continue Watching, albums, artists and genres, playlists, podcasts, radio, search</td>
</tr>
<tr>
<td valign="top"><b>Seeking</b><br>Frame previews, waveform for music, chapters, bookmarks, type a time to go there</td>
<td valign="top"><b>Capture</b><br>Record what plays, take snapshots, record the screen, convert files</td>
<td valign="top"><b>Around the house</b><br>Picture in picture, sleep timer, control it from your phone's browser, play on a Chromecast or DLNA device (<a href="#not-done-yet">untested</a>)</td>
</tr>
</table>

<img src="docs/media/panels.webp" alt="The playback, video, audio, subtitles and queue panels" width="100%">

## Android

<table>
<tr>
<td width="25%"><img src="docs/media/android-videos.webp" alt="The video library on a phone"></td>
<td width="25%"><img src="docs/media/android-lock.webp" alt="Controls on the lock screen"></td>
<td width="50%"><img src="docs/media/android-player.webp" alt="The video player on a phone"></td>
</tr>
</table>

The same design, made for touch. Videos and music keep playing when you leave the app or lock the phone. Double-tap to skip, swipe for brightness and volume, lock the controls, or shrink the video to picture in picture. It has an equalizer, sleep timer, bookmarks, playlists, podcasts and network streams.

## Keyboard

| | | | |
|---|---|---|---|
| **Space** | Play or pause | **V** | Next subtitle track |
| **← →** | Jump back or ahead | **Ctrl + / − / 0** | Subtitle size |
| **E**, **Shift+E** | Next, previous frame | **Shift+↑ ↓** | Move subtitles |
| **Shift+Space** | Play in reverse | **G H** | Subtitle delay |
| **Shift+L** | A-B loop | **B**, **J K** | Audio track, audio delay |
| **[ ]** | Slower, faster | **A**, **C** | Aspect ratio, crop |
| **Y** | Lyrics | **Ctrl+T** | Picture in picture |
| **Page Up / Down** | Change channel | **Ctrl+L** | Library |

You can change most of them under **⋯ → Keyboard Shortcuts** in the app.

## Privacy

There is no telemetry. What may go online is off until you choose it:

- **Subtitles** ask OpenSubtitles with a fingerprint of the file, then its title.
- **Lyrics** send the artist and title to LRCLIB when you press Search.
- **New versions** ask GitHub once a day. Nothing downloads or installs by itself.

Streams, podcasts, radio and TV lists connect to the addresses you add.

## Not done yet

- **Casting** finds devices through libVLC but hasn't been tested on a real Chromecast or DLNA device. [Tell us how it goes](https://github.com/FCGLITCHES/vlc-redesigned/issues).
- **English only** for now.
- **Windows and Android only.** The Windows app is built with WPF, so Linux and macOS would need a new one.
- **Android** doesn't have live TV, online subtitles, lyrics, the A-B loop or the light theme yet.
- Changing the theme restarts the app.
- The Windows files aren't code-signed, so Windows may warn about an unknown publisher. Checksums are with each release.

## Build it yourself

**Windows:** the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```
git clone https://github.com/FCGLITCHES/vlc-redesigned
cd vlc-redesigned
dotnet run --project src/VlcRedesign -c Release
```

**Android:** JDK 17 or later and the Android SDK.

```
cd android
./gradlew assembleDebug
```

Want to help? Start with [CONTRIBUTING.md](CONTRIBUTING.md). What changed is in the [changelog](CHANGELOG.md).

## Credits

<table>
<tr>
<td width="40%"><a href="https://www.youtube.com/watch?v=ERFeOgqk324"><img src="https://img.youtube.com/vi/ERFeOgqk324/maxresdefault.jpg" alt="Juxtopposed's video about redesigning VLC"></a></td>
<td>

**The design is by [Juxtopposed](https://www.youtube.com/@juxtopposed).** This project turns the [VLC Redesign (Community)](https://www.figma.com/community/file/1691465999134370980) file, licensed [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), into working apps. It was adapted for Windows and touch, and some icons and screens were added. Juxtopposed doesn't endorse this project.

[Watch the video](https://www.youtube.com/watch?v=ERFeOgqk324) that started it.

</td>
</tr>
</table>

- **[VideoLAN](https://www.videolan.org/)** for libVLC, which plays everything on Windows, and **[AndroidX Media3](https://github.com/androidx/media)**, which does on Android.
- **[KuchiSofts](https://github.com/KuchiSofts/vlc-redesign)** builds the same design on VLC 4, for Linux and macOS too. Seeing it pushed this one to add live TV, lyrics and more. No code is shared.
- Films by [Blender Studio](https://studio.blender.org/films/) and music by [Kevin MacLeod](https://incompetech.com/) in the pictures.

The source is [LGPL-2.1-or-later](LICENSE). The Windows download also contains a GPL-3.0 build of FFmpeg, which puts the download as a whole under GPL-3.0. Every part and its licence is in [THIRD-PARTY.md](THIRD-PARTY.md).
