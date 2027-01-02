**On Linux or a Mac? Please update.** In 1.1.0 and 1.1.1 films stood still on many of those computers. That is fixed, and the AppImage now brings everything it needs along.

- **Linux and Mac:** films move, and a 60 fps film plays at full speed. The app no longer closes on a file that can't be played, or crashes now and then when you close it during a film.
- **Linux and Mac:** 10-bit films need less work, 4K on Linux uses the graphics card (Intel, AMD), the graphics card also makes the colours, and the app opens in about half the time.
- **Mac:** take the download for your processor.
- **Linux:** the AppImage runs without VLC installed, and sound and full screen were checked on Arch, Fedora, Debian, Ubuntu and openSUSE with GNOME.
- **Windows:** brightness, contrast, saturation, hue and gamma give the right colours. On a Radeon card one of them could turn 10-bit films solid green, and gamma did nothing. Settings saved from last time are on the first film too.
- **Windows:** videos from phones and webcams keep their contrast, HDR films look right on normal screens, and camera .mov files and ProRes play smoothly.
- **Windows:** much less memory for 4K films, and far less work on computers without a graphics card.
- **Everywhere on a computer:** smooth after a jump as well. After moving in a film, or opening it where you left off, up to half the pictures were left out for as long as it played.
- **Everywhere:** the app finds new versions itself. A button downloads, checks and installs them.

**New: telemetry, on by default.** The app counts which features are used and where errors happen, with a random number instead of a name. Never file names, links or searches. It tells you before anything is sent, and you can turn it off there or later under Settings → Privacy. [What is sent](https://vlc.youssefbenaida.com/privacy)

If you have 1.1.1 or older, install this one by hand once. After that the app updates itself.

| Download | For |
|---|---|
| `vlc-redesigned-1.2.0-win64-setup.exe` | Windows 10 (1809 or later) and 11, 64-bit. Installs for you only, no administrator needed. |
| `vlc-redesigned-1.2.0-win64.zip` | The same without installing: unpack it and open `VlcRedesign.exe`. |
| `vlc-redesigned-0.5.0-android.apk` | Android 8.0 or later, phones and Android TV. |
| `vlc-redesigned-1.2.0-macos-arm64.dmg` | Mac with Apple silicon, macOS 14 or later. |
| `vlc-redesigned-1.2.0-macos-x86_64.dmg` | Mac with an Intel processor, macOS 14 or later. |
| `vlc-redesigned_1.2.0_amd64.deb` | Ubuntu 24.04, 64-bit. `sudo apt install ./vlc-redesigned_1.2.0_amd64.deb` also brings libVLC. |
| `vlc-redesigned-1.2.0-x86_64.AppImage` | Other 64-bit Linux. VLC doesn't have to be installed. |

The Windows files aren't code-signed yet, so Windows may warn about an unknown publisher. The Mac app isn't notarised: allow it the first time under System Settings → Privacy & Security → Open Anyway. `SHA256SUMS.txt` has the checksums.

The Mac and Linux versions have only run on test machines, none of them with a graphics card of its own, and Android TV and game controllers only on an emulator with simulated input. Reports are welcome.

Everything new and fixed is in the [changelog](https://github.com/FCGLITCHES/vlc-redesigned/blob/main/CHANGELOG.md). This is an unofficial project, not made or endorsed by VideoLAN.
