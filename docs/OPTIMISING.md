# Making it run well on every system

How we find out what is slow, what has been done, and what comes next. The story for users is on [the blog](https://vlc.youssefbenaida.com/blog/running-well-on-every-system).

## The goal

A 1080p film at 60 pictures a second shows all of them on an ordinary computer **without a graphics card**. A graphics card then makes it cheaper, and 4K and HDR possible on weaker machines. Work in that order: processor alone first, then the processor and the card together.

## Rules

1. **Count what reaches the screen.** The player's own counters say what it handed over, not what was seen. They once claimed 54 pictures a second where the window showed 46.
2. **Measure before and after, the same way.** The same file, computer and window size, with nothing else running. Check the computer's load first.
3. **Let it play for at least 6 seconds first.** The decoder fills its buffer at the start, and a short run blames the wrong part.
4. **Look at the picture as well.** Faster and wrong is not faster. Check HDR, a turned film, subtitles and an odd size.
5. **Repeat a surprising result.** One lost picture in 300 on a shared test machine can be the machine. Two runs in a row are the player.
6. **Compare players on the same machine, one after another.** GitHub's machines differ so much that one player showed 29 pictures a second on one and 57 on another.
7. **Keep what you learn** in the table below, with the numbers.

## How to measure

**Windows.** `python tools/measure.py VlcRedesign.exe film.mkv` prints the pictures a second in the window, the gaps and the processor cores used. The top of the file says how to make a film for it.

| To see | Add |
|---|---|
| A computer without a graphics card | `--card none` |
| A weak processor | `--card none --threads 2` |
| A filter or a turned picture | `--script "setvideo sharpen=1"`, `--script "setvideo rotation=90"` |

`--card none` only changes what the player does. GitHub's Windows machines really have no graphics card, so confirm there.

**Linux.** `.github/desktop/distro.sh` starts the AppImage on a distribution as a person would, and `seen.sh` records the window. Each picture of its film carries a number, so it names the ones that never appeared. The Desktop workflow does this on Ubuntu, Debian, Fedora, Arch and openSUSE.

**Mac.** The same workflow, with the Apple silicon and Intel apps. GitHub's Macs lose pictures by themselves, so the run first measures the machine alone.

**Android.** Nothing yet, see below. The statistics in the player show dropped pictures.

## Where each system stands

2 January 2027, version 1.2.0 in testing. 1080p at 60 pictures a second unless it says otherwise.

| System | Result | Still weak |
|---|---|---|
| Windows, no graphics card | 60 of 60 with 0.4 to 0.5 cores (was 2.3 to 2.6), also with two processor threads | Sharpening: about 46 of 60 on a Ryzen 5 5600H |
| Windows, graphics in the processor | 4K60 HDR without a skipped picture, graphics 17 % busy (Ryzen 7 7800X3D) | Older and weaker chips not measured |
| Windows, graphics card | 0.13 cores (RTX 3060 Laptop) | 8K60 doesn't play |
| Linux, no graphics card | 60 of 60 with 0.5 to 0.8 cores on three test machines. VLC 3, Vela, KuchiSofts and Hakone showed 29 to 60 there, with 2.0 to 3.1 cores | KDE, NVIDIA's driver and real computers not tried. On Arch and openSUSE some pictures are shown for less than 9 ms |
| Mac, Apple silicon | 336 to 360 of 360 in six seconds, depending on how busy the test machine is | The slow runs. No real Mac tried |
| Mac, Intel app on Apple silicon | 351 to 352 of 360 | Use the Apple silicon app. No Intel Mac tried |
| Android and Android TV | Films go straight to the screen | Speed not measured on a real device |

## What to do next

1. **Android.** Films now go straight to the screen (`SurfaceView`); only a turned, flipped or recoloured picture is drawn by the app (`TextureView`). In eight seconds of a 60 fps film the app drew 2 to 4 frames instead of 61 to 99. Next: measure dropped pictures, start time and memory for 1080p60 and 4K on an older phone and a cheap TV box. The emulator can't show speed: it manages about 8 pictures a second of a 60 fps film either way.
2. **Linux on real computers.** An Intel or AMD laptop first, then NVIDIA, on GNOME and KDE.
3. **A real Mac**, Apple silicon first, then Intel.
4. **Sharpening without a graphics card** on Windows. It is the only filter path still below full speed.
5. **Old integrated graphics** on Windows, from before HEVC and AV1 decoding, where the processor decodes and the graphics draw.
6. **Start time and memory** on all of them.

## Where the work happens

| Part | File |
|---|---|
| Choosing how a film is decoded and drawn, and catching up when it is too slow | `src/VlcRedesign/Services/PlayerService.cs` |
| Is there a graphics card? | `src/VlcRedesign/Services/SystemFeatures.cs` |
| Drawing on the processor (Windows) | `src/libvlc-cpudraw/cpudraw.c` |
| Converting 10-bit and 4:2:2 video (Windows) | `src/libvlc-deepcolour` |
| Brightness, contrast, saturation, hue and gamma on the graphics card (Windows) | `src/libvlc-cardadjust/cardadjust.c` |
| Colour conversion for filters, Linux and Mac | `src/VlcRedesign/Controls/FrameConverter.cs` |
| Drawing on Linux and Mac | `src/VlcRedesign.Desktop` |
| The Android player | `android/app/src/main/java/com/fcglitches/vlcredesign/ui/PlayerScreen.kt` |
