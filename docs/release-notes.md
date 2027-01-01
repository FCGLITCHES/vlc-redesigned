The first start on Windows is much faster: the installer now does the slow part, and the zip shows a small window while it works. Android is still 0.4.0, and Mac and Linux are unchanged from 1.1.0 apart from the number.

| Download | For |
|---|---|
| `vlc-redesigned-1.1.1-win64-setup.exe` | Windows 10 (1809 or later) and 11, 64-bit. Installs for you only, no administrator needed. |
| `vlc-redesigned-1.1.1-win64.zip` | The same without installing: unpack it and open `VlcRedesign.exe`. |
| `vlc-redesigned-0.4.0-android.apk` | Android 8.0 or later, phones and Android TV. |
| `vlc-redesigned-1.1.1-macos-arm64.dmg` | Mac with Apple silicon, macOS 14 or later. |
| `vlc-redesigned-1.1.1-macos-x86_64.dmg` | Mac with an Intel processor, macOS 14 or later. |
| `vlc-redesigned_1.1.1_amd64.deb` | Ubuntu 24.04, 64-bit. `sudo apt install ./vlc-redesigned_1.1.1_amd64.deb` also brings libVLC. |
| `vlc-redesigned-1.1.1-x86_64.AppImage` | Other 64-bit Linux, with VLC installed. |

The Windows files aren't code-signed yet, so Windows may warn about an unknown publisher. The Mac app isn't notarised: allow it the first time under System Settings → Privacy & Security → Open Anyway. `SHA256SUMS.txt` has the checksums.

The Mac and Linux versions have only run on test machines so far, and Android TV and game controllers only on an emulator with simulated input. Reports are welcome.

Everything new and fixed is in the [changelog](https://github.com/FCGLITCHES/vlc-redesigned/blob/main/CHANGELOG.md). This is an unofficial project, not made or endorsed by VideoLAN.
