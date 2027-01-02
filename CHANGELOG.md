# Changelog

Enjoying the player? [A small tip](https://vlc.youssefbenaida.com/donate?ref=changelog-github) helps me maintain it.

## 1.2.1 (Windows, Mac and Linux)

**New**

- **A guided first start.** A few short steps: the look, where your media is, the default player and what may go online. It's also in Settings › General, to go through again.
- **Make it your default player for videos and music.** The same place shows what opens your files now.
  - Windows: the installer now tells Windows what the player can open, and the button goes straight to its page in Windows' settings, where you confirm.
  - Mac: one button for videos and one for music. From macOS 26.4 on, macOS asks about each type in turn.
  - Linux: one button for videos and one for music. An AppImage also gets its place in the menu that way.
- **A volume limit you can see.** Settings › Audio › Maximum volume stops the volume at 100% if you like. The volume meter is now full at your limit instead of about two thirds, and an explanation next to the setting says what louder than 100% does.
- **What's new**, in About, next to **Leave a tip**, which used to say Donate.

**Fixed**

- **Linux: Dolby and DTS films are heard at every speed.** With a TV, soundbar or receiver that takes AC3, E-AC3 or DTS as it is, the sound went silent at any speed but 1x. At other speeds the app now decodes it itself.
- **Linux: Open File and Open Folder start in your Videos**, or at home when there are none. They started at "Recent", which is often empty, so there was nothing to choose.
- **A file window that doesn't open says why.** On a Linux desktop without a file picker for apps, Open File looked like a button that does nothing. Files on a server opened in the file manager now play too.
- **10-bit films with an effect take half the work on Windows.** Turned, sharpened or reversed, 4K at 60 pictures a second came at 41 to 48 and now stays at 60.
- **Films go on after the app stood still.** With an effect on, a 10-bit film could stay frozen or slow after the whole app had been suspended.
- **No crash while radio plays in a large window on Windows.** With the Horizon picture for music, a stream could close the app.
- **Mac: .mkv files open with a double-click** when no other player is installed, and so do .opus, .ape, .vob and others macOS has no name for.
- **A folder with nothing to play in it says so** instead of doing nothing.
- Switching to a profile with a higher volume limit no longer turns its volume down.

**Telemetry**

- **Telemetry also says what it runs on**: processor, graphics card and driver, memory, screen and language, because many faults happen on one kind of device only. Those who already have the app are told once before it's sent, with a button to turn telemetry off. It also notices when the app closed by itself, and which part was used last.

## 0.5.1 (Android)

- **A guided first start.** A few short steps: the look, where your media is, the default player and what may go online.
- **Make it your default player for videos and music**, also in Settings › Playback. Android asks which app to use; choose Always.
- **It asks for access to your media after saying what it's for**, not the moment the app opens.
- **TV and radio lists open.** An .m3u or .pls link with many channels failed as "manifest malformed"; now its channels go in the queue. Streams without a file ending are recognised as well.
- **Playlist files on the phone open**, when they hold addresses of channels or radio stations.
- **More streams play.** Links with a name and password in them, and those that lead from http to https, were refused.
- **A film that isn't completely there plays** as far as it goes, such as an .mkv that is still downloading.
- **A second try when the phone's decoder gives up**, with Android's own decoder, from where the film stopped.
- **Errors in plain words**, such as "There is nothing at this address any more".
- **What's new**, in About, next to **Leave a tip**, which used to say Donate.
- **Telemetry also says what it runs on**: the make and model of the phone or TV, processor, memory, screen and language. Those who already have the app are told once before it's sent, with a button to turn telemetry off. It also notices when the app closed by itself, and which part was used last.

## 1.2.0 (Windows, Mac and Linux)

**Fixed on Mac and Linux**

- **Films move.** In 1.1.0 and 1.1.1 the picture was only drawn again when something else in the window changed, so a film could show one picture every few seconds.
- **60 pictures a second stay 60.** The film no longer waits for the rest of the window, so a menu or a busy moment doesn't hold it up, and a picture that couldn't be drawn in time is shown next instead of being lost.
- **Much less work per picture on Macs with Apple silicon**, and on older PCs without AVX2. The fast colour conversion only ran on newer Intel and AMD processors.
- **Smooth after a jump as well.** After moving in a film, or opening it where you left off, up to half the pictures were left out for as long as it played.
- **No crash when closing** while something plays, which happened now and then.
- On Mac, turning hardware decoding off in Settings now does that.
- **No crash on a file that can't be played.** The app closed as soon as libVLC had an error to report.
- **The AppImage needs nothing else installed.** It brings libVLC along, so "libVLC was not found" is gone on Arch, Fedora and others.
- It starts on systems without the older X11 libraries.
- On GNOME, leaving full screen works the first time; the window used to jump back.
- Without a working sound output the message about it comes once, not a hundred times a second.
- **10-bit films take less work.** Most newer HEVC films have ten bits a colour, and every picture went through a slow step on a single thread.
- **4K on Linux uses the graphics card** where it has a VA-API driver (Intel, AMD). The pieces for it were missing from the AppImage, so the processor did everything. When the card turns out slower, the app goes back to the processor by itself, and if a graphics driver ever takes the app down, it stays with the processor from then on.
- **The graphics card makes the colours** on every Mac, and on Linux where there is one. The processor used to do that for each picture; now it hands over less than half the data and has more room when the computer is busy. On a Mac, 4K at 60 pictures a second is shown in full detail instead of 1080p.
- **The app opens in about half the time.** It is now compiled when it is packed instead of at every start.
- On a computer too slow for a film, it drops some pictures instead of standing still.
- One file that can't be played no longer holds up the thumbnails of the others for ten seconds.
- On Linux, when the graphics driver shows only a few pictures a second, the app notices and draws without the graphics card.

**New**

- **Updates from inside the app.** When there is a new version, a button downloads it, checks it and restarts. It is also in About.
- **A way to leave a tip**, in About and the menu.
- **Telemetry**, on by default. The first start says so before anything is sent, and you can turn it off there or in the settings. It counts which parts are used and where errors happen, never what you play.

**Better pictures on Windows**

- **Smooth after a jump as well.** After moving in a film, or opening it where you left off, up to half the pictures were left out for as long as it played: 4K at 60 a second came out at 29.
- **Camera .mov files and ProRes play smoothly.** 10 and 12-bit 4:2:2 and 4:4:4 video showed about 7 of 60 pictures a second, as it does in VLC 3. It now plays at full speed, 4K60 included, with the right colours and contrast. 8-bit 4K60 screen recordings in 4:2:2 and 4:4:4, which reached 20 to 32, play at full speed as well.
- **Brightness, contrast, saturation, hue and gamma give the right colours.** With the graphics card decoding, one of them was enough to turn 10-bit films solid green on a Radeon. 8-bit films got other colours than the setting asks for, and gamma did nothing. The graphics card still does the work, also for 4K60, and where it can't, the processor decodes the film while one of them is on.
- **Videos from phones and webcams no longer get too much contrast.** Many of them use the full range of brightness, which libVLC 3 stretched once more: the darkest and brightest parts were lost. On a chart of 24 colours the largest error went from 18 to 4 steps of 255.
- Picture settings saved from last time are on the first film too. It used to open without them.
- **More accurate colours on HDR screens.** libVLC 3 uses two wrong numbers for green in BT.2020 video, which made greens 12 to 19 % too dark and reds slightly orange. The average colour error went from 5.6 to 1.9 (dE ITP, 24 known colours).
- **HDR films on normal screens are no longer pale and dark.** The average colour error went from 58.0 to 40.9, and for a skin tone from 23.6 to 2.3.
- **Less memory for films.** When the graphics card decodes, a 4K HDR film now takes about 520 MB instead of 1.8 GB, and starts a little sooner. The app learns which kinds of video your card decodes, so it works from the second film of a kind on.

**Computers without a graphics card (Windows)**

- **The player no longer needs one.** Without a graphics card, or without its driver, Windows imitates one on the processor, which is slow. The app now notices and draws the picture itself, HDR included. On two test computers without a card, a 1080p60 video used 2.3 to 2.6 processor cores before and uses 0.4 to 0.5 now, decoding included; 4K30 went from 1.6–1.8 to 0.6–0.7. With only two processor threads, 1080p60 went from about 41–44 pictures a second to all 60.
- Turning and mirroring the picture works at full speed there too.
- **Slow computers catch up.** When the processor can't keep up with a video, the player now skips work that is hardly visible. 4K30 H.264 on two processor threads went from about 17 to 30 pictures a second on a laptop, a few seconds into the film.

## 0.5.0 (Android)

- **Updates from inside the app.** A new version is downloaded on Wi-Fi and installed when you tap **Update**, on Home or in About. Android asks once whether VLC may install apps.
- **Streams from your own network work on Android 17**, which blocks them until you allow it. The app now asks when you open one.
- **Films take less work.** They go straight to the screen now. The app used to draw every picture once more, and still does while you turn, flip or recolour one.
- **Snapshots have the film's full size** instead of the size it has on your screen.
- An **About** page, with a way to **leave a tip**.
- **Telemetry**, on by default, with the same notice first and a switch in the settings.

## 1.1.1 (Windows, Mac and Linux)

- **Faster first start on Windows.** The first launch opened every libVLC plugin before showing a window, which took 16 seconds on one computer. The installer now does that, and the zip shows a small window while it happens.
- Mac and Linux are the same as 1.1.0.

## 0.4.0 (Android)

**New**

- **Android TV.** The same app and APK, with the menu on the left, larger text and a clear outline around what is selected. Tested on the Android 16 emulator, not on a real television.
- **Remote control.** OK plays and pauses, left and right jump, holding them seeks, and up and down reach the buttons. Hold OK on a video or song for its menu. Play, pause, fast forward, rewind, next and previous keys work.
- **Game controllers**, on TV and connected to a phone. The stick or D-pad moves, A selects and B goes back. In the player, L1 and R1 change the file, L2 and R2 rewind and fast forward, X opens subtitles, Y the side panel, Start pauses and the right stick sets the volume. Tested with simulated input, not with a real controller.
- Touch-only settings are hidden on TV: swipes, double-tap, screen lock and rotation.

**Fixed**

- Videos that start with a black picture get a thumbnail from later in the film.
- Widescreen films show their real resolution: 1080p instead of 720p.
- The time left on Home stays readable over a bright picture.
- After you turn down access to your media once, **Allow** asks again instead of opening the system settings.
- The check mark in menus sits at the right edge.

## 1.1.0 (Mac and Linux)

The first version for both, built from the same code as the Windows app: library, films, music, live TV, subtitles, lyrics, visualizers, reverse playback, A-B loop, themes and customizing. Media keys work on Linux.

Checked with test scripts on Ubuntu 24.04 and macOS, not yet by people on their own computers. Without HDR output, screen and sound recording, capture devices and the icon next to the clock.

## 1.1.0 (Windows), 0.3.0 (Android)

The first version for Windows with everything below, and the Android app beside it.

**New on Windows**

- **Live TV**: M3U links and files, Xtream logins, XMLTV guides, groups, favorites, search by channel or show, Page Up and Page Down to zap, Backspace for the last channel.
- **Subtitles**: find them online, resize and move them while you watch, see every line on the seek bar. After you pick the same language a few times, new videos start with it.
- **Lyrics** that follow the song, from a file beside it, its tags, or LRCLIB when you ask.
- **Light theme**, or the same as Windows.
- **A-B loop**, buttons for the next and previous frame, and playing on a Chromecast or DLNA device (not yet tested on a real one).
- **Keyboard**: change subtitle and audio track, delay, aspect ratio and crop without opening a panel.
- A welcome screen on the first start, and a check for new versions that is off until you turn it on.

**Fixed on Windows**

- Dolby Vision profile 5 files have the right colours instead of green and purple.
- HDR settings reach the screen again.
- A green line along the bottom of some TV recordings and streams.
- Frame timing at very slow speeds.

**Fixed on Android**

- Background playback and library loading fixes.
