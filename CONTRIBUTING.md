# Contributing

Bug reports and pull requests are welcome. For a larger change, open an issue first so nobody does the work twice.

**Windows app.** .NET 9 SDK, Windows 10 1809 or later: `dotnet run --project src/VlcRedesign -c Release`.

**Mac and Linux app.** .NET 10 SDK and VLC: `dotnet run --project src/VlcRedesign.Desktop -c Release`. It links the Windows app's code: `Compat` gives WPF's names on Avalonia, `Platform` holds what differs by system. Build both after changing shared code.

**Android app.** JDK 17 or later and the Android SDK: `cd android && ./gradlew assembleDebug`.

- Colours go through `Kit.Frozen` in code or `{ctl:Tone #191919}` in XAML, written as the dark design's own value. The light theme follows from that.
- Icons are 24 × 24 SVGs in `src/VlcRedesign/Assets/Icons`. Selected ones end in `-active`.
- Anything that goes online must be off until the person asks for it. Only the update check and telemetry are on by default; telemetry says so before it sends anything, can be turned off, and never includes file names, links or searches.
- To run the app without touching your own settings, set `VLC_REDESIGN_SETTINGS_DIR` to an empty folder.
- For playback changes, say which file, screen and graphics card you tested with. Jump in the film and open it where you left off as well; playing it from the start isn't enough. [docs/OPTIMISING.md](docs/OPTIMISING.md) says how to measure and what is next.

By contributing you agree that your work is published under this project's licence (LGPL-2.1-or-later).
