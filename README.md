<img src="docs/media/banner.webp" alt="VLC Redesigned for Windows, Mac, Linux, Android and TV: the library in the dark and light themes, and the phone app" width="100%">

<p align="center">
<br>
<a href="https://vlc.youssefbenaida.com/download/windows?ref=github"><img src="docs/media/get-windows.webp" alt="Get it for Windows: installer, Windows 10 and 11" width="32%"></a>
<a href="https://vlc.youssefbenaida.com/download/mac?ref=github"><img src="docs/media/get-mac.webp" alt="Get it for Mac: Apple silicon, macOS 14 and later" width="32%"></a>
<a href="https://vlc.youssefbenaida.com/download/linux?ref=github"><img src="docs/media/get-linux.webp" alt="Get it for Linux: .deb for Ubuntu 24.04" width="32%"></a>
<a href="https://vlc.youssefbenaida.com/download/android?ref=github"><img src="docs/media/get-android.webp" alt="Get it for Android: APK for phones and TV, Android 8 and later" width="32%"></a>
<a href="https://vlc.youssefbenaida.com/download/windows-zip?ref=github"><img src="docs/media/get-zip.webp" alt="Portable zip for Windows, nothing to install" width="32%"></a>
<a href="https://vlc.youssefbenaida.com/?ref=github#download"><img src="docs/media/get-more.webp" alt="More downloads: AppImage, Intel Mac, checksums" width="32%"></a>
</p>

<p align="center">
<a href="https://vlc.youssefbenaida.com/?ref=github"><b>Website</b></a> &nbsp;·&nbsp; <a href="docs/media/trailer.mp4">Watch the trailer</a> (70 s) &nbsp;·&nbsp; <a href="CHANGELOG.md">What's new</a> &nbsp;·&nbsp; <a href="https://vlc.youssefbenaida.com/donate?ref=github"><b>Leave a tip</b></a> &nbsp;·&nbsp; <a href="#not-done-yet">What's missing</a>
<br><br>
<sub>An unofficial project, not made by VideoLAN. Design by <a href="https://www.youtube.com/@juxtopposed">Juxtopposed</a>.</sub>
<br><br>
</p>

VLC plays almost anything. This gives it an interface you'll want to look at, on your computer, your phone and your TV. Every window below is the real app, recorded while it played.

<br>

<img src="docs/media/tv.webp" alt="Live TV: choosing a channel from the list, then switching between channels while the guide shows what is on" width="100%">

Paste your provider's M3U link or Xtream login and your channels appear, with the guide if the list names one. Search by channel or by what's on, and keep your favorites. **Backspace** goes back to the last channel. Links and passwords are stored encrypted. No channels are included.

<br>

<img src="docs/media/yours.webp" alt="Left: subtitles growing and moving up during a film. Right: dragging buttons onto the control bar" width="100%">

**Subtitles** can be found online without an account, then resized and moved while the film plays. Each line is marked on the seek bar, and pointing at a mark shows what is said there. Pick the same language a few times and new videos start with it.

**Buttons** go wherever you drag them. There are more than thirty, from frame stepping to lyrics, and any you don't want can go.

<br>

<img src="docs/media/accents.webp" alt="The same music visualizer in all nine accent colours" width="100%">

Choose dark, light, or the same as your computer.

<br>

<img src="docs/media/control.webp" alt="Left: a part of a film repeating between two marks. Right: the playback, video, audio, subtitle and queue panels opening beside a film" width="100%">

**Shift+L** marks the start and end of a part to repeat. **E** steps one frame, and **Shift+Space** plays in reverse. The panels open beside the picture, so you see each change as you make it.

<br>

<img src="docs/media/music.webp" alt="Left: three music visualizers. Right: lyrics following a song" width="100%">

The visualizers are drawn from the sound. Click a line of the lyrics to jump to it.

<br>

<img src="docs/media/desktop.webp" alt="Left: a film playing in the app on macOS. Right: a music visualizer in the app on Linux" width="100%">

The Mac and Linux app is new and built from the same code as the Windows one. [What's different](#mac-and-linux)

<br>

<img src="docs/media/android.webp" alt="The Android app: a film playing in landscape and the home page" width="100%">

Playback continues when you leave the app or lock the phone. Double-tap to skip, swipe for brightness and volume, lock the controls, or shrink the film to picture in picture.

<br>

<img src="docs/media/bigscreen.webp" alt="The Android TV app: the menu on the left and a film to continue" width="100%">

It's the same APK. OK pauses, left and right jump, and holding them seeks. A game controller works on the TV, and with your phone.

<br>

## Everything else

- **Picture:** HDR10 and Dolby Vision profile 5, hardware decoding, colour and sharpness filters, zoom, rotate, crop
- **Sound:** equalizer, up to 200% volume, night mode, loudness levelling, headphone surround, audio delay
- **Library:** Continue Watching, albums, artists and genres, playlists, podcasts, radio, search
- **Seeking:** frame previews, a waveform for music, chapters, bookmarks, type a time to go there
- **Capture:** record what plays, take snapshots, record the screen, convert files
- **Around the house:** picture in picture, sleep timer, control from your phone's browser, casting ([untested](#not-done-yet))

That list is for Windows. [Mac and Linux](#mac-and-linux) have most of it. Android has the equalizer, sleep timer, bookmarks, playlists, podcasts and network streams.

<details>
<summary><b>Keyboard shortcuts</b></summary>
<br>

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

You can change most of them under **⋯ → Keyboard Shortcuts** in the app. On a Mac, **⌘** works as **Ctrl**, which is what the menus still say.

</details>

## Mac and Linux

**Mac:** the app isn't notarised by Apple, so macOS blocks it the first time. Allow it under **System Settings → Privacy & Security → Open Anyway**. VLC itself doesn't have to be installed.

**Linux:** the [AppImage](https://vlc.youssefbenaida.com/download/linux-appimage?ref=github) is for any distribution and needs nothing else installed, not even VLC. Make it executable and open it. On Ubuntu and Debian, `sudo apt install ./vlc-redesigned_*_amd64.deb` installs the package and libVLC with it.

Not in these versions: HDR output, recording the screen or the computer's sound, capture devices and the icon next to the clock. Saved TV links are encrypted here too, but the key is a file only your account can read, not one the system guards as on Windows.

Each version is tried on Arch, Fedora, Debian, Ubuntu and openSUSE with GNOME's Wayland compositor and no VLC installed, and on macOS with the Apple and Intel apps. Those are test machines without a real graphics card. If the film stutters on yours, turn on **Settings → Performance → Software rendering** and [say how it went](https://github.com/FCGLITCHES/vlc-redesigned/issues).

## Privacy

From 1.2.0 (0.5.0 on Android), **telemetry** is on by default: which features are used and where errors happen, with a random number instead of a name. Never file names, links or searches. The app tells you before it sends anything, and you can turn it off there or later under **Settings → Privacy** (on Android, **Settings → Your data**). [Everything it sends](https://vlc.youssefbenaida.com/privacy). Versions up to 1.1.1 have none.

The rest is up to you:

- **Subtitles** ask OpenSubtitles with a fingerprint of the file, then its title.
- **Lyrics** send the artist and title to LRCLIB when you press Search.
- **New versions** ask GitHub once a day. Nothing downloads or installs by itself.

Streams, podcasts, radio and TV lists connect to the addresses you add.

## Not done yet

- **Casting** finds devices through libVLC but hasn't been tested on a real Chromecast or DLNA device. [Tell us how it goes](https://github.com/FCGLITCHES/vlc-redesigned/issues).
- **English only** for now.
- **Mac and Linux** are new and little tested. KDE and NVIDIA's Linux driver haven't been tried.
- **Android** doesn't have live TV, online subtitles, lyrics, the A-B loop or the light theme yet.
- **Android TV** has been tested on the Android 16 emulator, not on a real television.
- **Game controllers** on Android have been tested with simulated input, not with a real controller.
- Changing the theme restarts the app.
- The Windows files aren't code-signed, so Windows may warn about an unknown publisher, and macOS asks as described above. Checksums are with each release.

## Build it yourself

**Windows:** the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```
git clone https://github.com/FCGLITCHES/vlc-redesigned
cd vlc-redesigned
dotnet run --project src/VlcRedesign -c Release
```

**Mac and Linux:** the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), and VLC installed.

```
dotnet run --project src/VlcRedesign.Desktop -c Release
```

**Android:** JDK 17 or later and the Android SDK.

```
cd android
./gradlew assembleDebug
```

Want to help? Start with [CONTRIBUTING.md](CONTRIBUTING.md). What changed is in the [changelog](CHANGELOG.md).

## Support it

I'm Youssef, and I make this on my own. It's free, has no ads, and nothing in it is locked. If you enjoy it, you can [leave me a tip](https://vlc.youssefbenaida.com/donate?ref=github). Even a small one helps me keep maintaining the app and its website. Telling me [how it runs on your system](https://github.com/FCGLITCHES/vlc-redesigned/issues) helps just as much, above all on a Mac or Linux, which I can't test on real computers.

## Credits

The design is by **[Juxtopposed](https://www.youtube.com/@juxtopposed)**, from [the video about redesigning VLC](https://www.youtube.com/watch?v=ERFeOgqk324). This project turns the [VLC Redesign (Community)](https://www.figma.com/community/file/1691465999134370980) file, licensed [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/), into working apps. It was adapted for Windows and touch, and some icons and screens were added. Juxtopposed doesn't endorse this project.

- **[VideoLAN](https://www.videolan.org/)** for libVLC, which plays everything on Windows, Mac and Linux, and **[AndroidX Media3](https://github.com/androidx/media)**, which does on Android.
- **[KuchiSofts](https://github.com/KuchiSofts/vlc-redesign)** builds the same design on VLC 4, also for Linux and macOS. Seeing it pushed this one to add live TV, lyrics and more. No code is shared.
- Films by [Blender Studio](https://studio.blender.org/films/) and music by [Kevin MacLeod](https://incompetech.com/) in the pictures.

## Licence

The source is [LGPL-2.1-or-later](LICENSE). The Windows download also contains a GPL-3.0 build of FFmpeg, which puts the download as a whole under GPL-3.0. The Mac download contains VLC's own plugins, which are GPL-2.0-or-later. Every part and its licence is in [THIRD-PARTY.md](THIRD-PARTY.md).

This is an unofficial project. It isn't made or endorsed by [VideoLAN](https://www.videolan.org/), which owns the *VLC* and cone trademarks and makes [the official player](https://www.videolan.org/vlc/). Please report problems with this one [here](https://github.com/FCGLITCHES/vlc-redesigned/issues), not to them.

<br>

<img src="docs/media/end.webp" alt="Free. Open source. No ads, no account." width="100%">
