# Open Display Panel

Windows 11 app (.NET 10, WinUI 3, x64) that controls a real monitor over DDC/CI. See README.md for features and supported displays.

## Commands

- Build: `dotnet build -c Release`
- All tests: `dotnet test --project tests/Odp.Core.Tests -c Release`
- One test class: `dotnet test --project tests/Odp.Core.Tests -c Release --filter "FullyQualifiedName~SettingsTests"`
- Try the interface without a monitor (Debug only): `dotnet run --project src/Odp.App -- --fake=ok`
  Other kinds: `slow`, `fail`, `dead`, `other`, `two`, `none`. Add `-light` for the light theme.

Warnings are errors. CI builds only Release, but the fakes are compiled into the app only in Debug. After changing `FakeMonitor.cs`, `FakeWindows.cs` or `FakeParts.cs`, also run `dotnet build`.

CI restores with `--locked-mode`. After changing a package, run `dotnet restore` and commit the changed `packages.lock.json` files. Update THIRD-PARTY-NOTICES.txt if the package ships in the download.

## Real hardware

- Use `--fake` to run the app. Without it, the app controls the user's real monitor: ask first.
- Do not set `ODP_HARDWARE=1` unless the user asks and is at the PC.
- Do not add codes to `Writable` in `DdcTransport.cs` without the user's explicit approval. Some codes can turn a monitor off or disable its buttons.
- In `src/Odp.Core/Models/*.json`, `evidence` says how a fact is known: `Measured` (tried on the real monitor), `Documented` (in the manual), `Reported` (by someone else) or `Untested`. Never write `Measured` for something that was not tried.

## Design rules

- `Odp.Core` holds all rules and is testable without a display. `Odp.App` holds only the interface.
- Monitor calls run inside a `MonitorQueue` job, never on the UI thread.
- A successful write proves nothing. Read the value back, and show what was read.
- Never write to the monitor at startup, after wake or on a timer.
- Take time from the injected `TimeProvider`, and put delays in `Timing.cs`, so tests need no real waiting.
- No network access, no telemetry, no administrator rights.
- Logs and the diagnostics report never contain serial numbers, user names, paths, profile names or exception messages.

## Git

- `main` is protected on GitHub: no direct pushes, no force-pushes. Work on a branch and open a pull request. It is squash-merged once `build` passes.
- Never change, disable or work around the ruleset, and never merge a pull request, unless the user asks for it.
- Pushing a `v*` tag builds a draft release. Do it only when the user asks for a release.
- This repository is public. Do not commit personal paths, serial numbers, email addresses, planning notes or `.claude/`.
