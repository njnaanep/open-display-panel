# Open Display Panel

One Windows app for the settings of your monitor. No more searching through the monitor's button menu, Windows Settings and the graphics driver.

![The Picture page with brightness, contrast, color warmth and sharpness](.github/images/picture.png)

- **Everything in one place.** Brightness, contrast, color, sharpness, game modes, input, headphone volume, refresh rate, resolution and orientation.
- **Quick controls next to the clock** for the settings you change most.
- **Nothing happens behind your back.** If a color or game mode changes your brightness, the app says so and puts it back where the monitor allows it.
- **Easy to reverse.** Undo with one click or Ctrl+Z. A risky refresh rate or resolution goes back by itself if you do nothing.
- **Settings that only the monitor's buttons can change** come with step-by-step instructions.
- **Private.** It does not use the network and collects nothing.

## Will it work with my monitor?

| Display | Status |
|---|---|
| AOC 24G2W1G4 (24G2 series), DisplayPort | Tested on one unit |
| Other external monitors with DDC/CI | Should start and show only the settings the monitor itself reports. **Not tested** |
| Built-in laptop screens, wireless displays | Not supported |

You need Windows 11, 64-bit (x64). With several monitors, the app controls the Windows main display.

## Install

1. Download `OpenDisplayPanel-…-win-x64.zip` from [Releases](../../releases).
2. Unzip it into a folder of its own, not directly into Downloads.
3. Start `OpenDisplayPanel.exe`.

The app is not signed, so Windows may show "Windows protected your PC". If you trust this download, choose **More info**, then **Run anyway**. Smart App Control blocks unsigned apps completely; please do not turn it off for this one. You can compare the SHA-256 of the zip with the one in the release, or build the app yourself.

**Update:** exit the app from its tray menu and replace the folder.
**Remove:** turn off *Start with Windows*, exit, then delete the folder and `%LOCALAPPDATA%\OpenDisplayPanel`.

## Known limits

- This is an early version. It has run on one PC with one monitor so far.
- Switching the input depends on the monitor. Coming back by itself is not tested while the other input shows a picture, so know where the monitor's input button is before you try.
- FreeSync and color settings of the graphics card are not changed here. The app opens AMD Software instead.
- Overdrive, shadow control, low blue light and similar settings are only reachable with the monitor's buttons.
- Factory reset is left out until it has been tested.

## Something does not work

Open **Help and diagnostics** and press **Copy report**, then [open an issue](../../issues) and paste it. The report has no serial numbers, file paths or profile names. You can read it before you send it.

If the monitor does not respond, check that **DDC/CI** is on in its menu.

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Keep the folder path short, because one of the build tools cannot handle long paths.

```powershell
dotnet build -c Release
dotnet test --project tests/Odp.Core.Tests -c Release
dotnet publish src/Odp.App -c Release -o out/OpenDisplayPanel
```

To try the interface without touching a monitor, make a Debug build and start it with `--fake=ok` (or `slow`, `fail`, `dead`, `other`, `two`, `none`).

Tests marked `Hardware` read from the real monitor. They run only if you set `ODP_HARDWARE=1`.

### Adding your monitor

Without a file for your model, the app uses general names and offers only what the monitor reports. `src/Odp.Core/Models` holds one JSON file per tested model, with its names, side effects and button steps. Please add only what you have tried on the real monitor, and mark the rest `Untested`.

## License

The source code is under the [MIT license](LICENSE). The download also contains Microsoft components under their own terms, see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt). By using the download you also agree to those terms.

This is an independent project. It is not affiliated with AOC, AMD or Microsoft. All names belong to their owners.
