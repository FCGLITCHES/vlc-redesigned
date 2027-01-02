**Already on 1.2.0, or 0.5.0 on Android?** The app finds this version itself: press **Update** in the message or in About.

- **Everywhere:** a guided first start in a few short steps: the look, where your media is, and what may go online. It can also make the app your default player for videos and music. On a computer you find it again under Settings → General.
- **Linux:** Dolby and DTS films (AC3, E-AC3, DTS) are heard at every speed. On a TV, soundbar or receiver that takes them as they are, the sound went silent at any speed but 1x.
- **Linux:** Open File and Open Folder start in your Videos. They used to start at a list that is often empty, so there was nothing to choose. If the system has no file window for apps, the app says so instead of doing nothing.
- **Windows:** 10-bit films with an effect on (turned, sharpened, reversed) keep up at 4K and 60 fps. They came at 41 to 48 pictures a second. They also go on after the whole app has been suspended.
- **Windows:** the Horizon picture for music no longer closes the app while radio plays.
- **Windows, Mac and Linux:** you can limit the volume to 100% under Settings → Audio, and the volume meter is full at your limit.
- **Android:** TV and radio lists (.m3u, .pls) open, as links and from the phone. More streams play, such as those with a name and password in the link.
- **Android:** a film that isn't completely there, such as one that is still downloading, plays as far as it goes. When the phone's decoder gives up, the app tries again with Android's own. Errors are in plain words.

**Telemetry now also says what it runs on**, because many faults happen on one kind of device only: processor, graphics card and its driver, memory, screen, language, and the make and model of a phone or TV. If you already have the app, it tells you once before that is sent, with a button to turn telemetry off. Never file names, links or searches. [What is sent](https://vlc.youssefbenaida.com/privacy)

If you have 1.1.1 or older, install this one by hand once. After that the app updates itself.

| Download | For |
|---|---|
| `vlc-redesigned-1.2.1-win64-setup.exe` | Windows 10 (1809 or later) and 11, 64-bit. Installs for you only, no administrator needed. |
| `vlc-redesigned-1.2.1-win64.zip` | The same without installing: unpack it and open `VlcRedesign.exe`. |
| `vlc-redesigned-0.5.1-android.apk` | Android 8.0 or later, phones and Android TV. |
| `vlc-redesigned-1.2.1-macos-arm64.dmg` | Mac with Apple silicon, macOS 14 or later. |
| `vlc-redesigned-1.2.1-macos-x86_64.dmg` | Mac with an Intel processor, macOS 14 or later. |
| `vlc-redesigned_1.2.1_amd64.deb` | Debian 13 and Ubuntu 24.04 or later, 64-bit. `sudo apt install ./vlc-redesigned_1.2.1_amd64.deb` also brings libVLC. |
| `vlc-redesigned-1.2.1-x86_64.AppImage` | Other 64-bit Linux. VLC doesn't have to be installed. |

The Windows files aren't code-signed yet, so Windows may warn about an unknown publisher. The Mac app isn't notarised: allow it the first time under System Settings → Privacy & Security → Open Anyway. `SHA256SUMS.txt` has the checksums.

The Mac and Linux versions have only run on test machines, none of them with a graphics card of its own, and Android TV and game controllers only on an emulator with simulated input. Reports are welcome, above all from Mac and Linux.

Everything new and fixed is in the [changelog](https://github.com/FCGLITCHES/vlc-redesigned/blob/main/CHANGELOG.md). I'm going to keep maintaining the app. If you enjoy it, [a small tip](https://vlc.youssefbenaida.com/donate?ref=release-121) helps. This is an unofficial project, not made or endorsed by VideoLAN.
