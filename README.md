# MathcadVCS

A safety net for **Mathcad 15**: automatic snapshots, a version history for every worksheet, and a warning when a
save comes out corrupted.

Mathcad 15 can crash or write a broken file when it saves a sheet containing an expression it can't handle, and its
own autosave is easy to lose. MathcadVCS runs in the system tray and quietly keeps copies so a bad save never costs you
your work.

## What it does

- **Auto-snapshots.** Every 2 minutes (configurable), each open worksheet with unsaved changes is copied into the history.
  The copy is made by Mathcad itself (`Worksheet.SaveAs` to a private folder), so it is exactly what is on screen.
  Your own file is never touched.
- **Captures your saves.** Each time a worksheet's file changes on disk, the new file is stored as a version.
- **Detects corrupted saves.** Every stored version is checked: XML well-formedness, Mathcad's XML schema, and the MD5
  digest Mathcad embeds in each file. If a save comes out truncated or invalid, a tray alert tells you and points to
  the last good version.
- **Warns about errored regions.** Regions Mathcad marks as errored at snapshot time are recorded and shown in a tray
  notification.
- **Recovers work after a close.** Because Mathcad clears its own "unsaved changes" flag when a copy is saved (see
  below), MathcadVCS watches for a sheet being closed while its newest edits exist only in a snapshot, and offers to
  write them back.
- **History window.** Double-click the tray icon to browse versions per worksheet. From there you can:
  - open any version as a copy in Mathcad;
  - save a version somewhere else;
  - restore a version over the original (the current file is kept in history first, so you can undo a restore);
  - compare two versions in Mathcad's own *Worksheet Compare* tool.

## Requirements

- Windows, with Mathcad 15 installed (default path `C:\Program Files (x86)\Mathcad\Mathcad 15`).
- .NET 10 SDK to build. Running a published build needs the .NET 10 Desktop Runtime.
- Worksheets saved as `.xmcd` (Mathcad 15's default). `.xmcdz` sheets are snapshotted and checked too. Legacy binary
  `.mcd` files are versioned but can't be checked for integrity.

## Build and run

```powershell
dotnet build
dotnet test
.\src\MathcadVCS.App\bin\Debug\net10.0-windows\MathcadVCS.exe
```

A standalone build:

```powershell
dotnet publish src/MathcadVCS.App -c Release -r win-x64 --self-contained false -o publish
```

The tray menu has "Start with Windows" to launch it at login.

To install for everyday use, run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

It publishes a Release build to `%LOCALAPPDATA%\Programs\MathcadVCS`, registers it to start with Windows, and
starts it. Rerun it after pulling changes to update the installed copy; version history is kept.

## Where things are stored

| What | Where |
|---|---|
| Versions | `%LOCALAPPDATA%\MathcadVCS\history\<sheet>_<hash>\versions\` |
| Version index | `...\index.jsonl` (one JSON line per version) |
| Settings | `%LOCALAPPDATA%\MathcadVCS\settings.json` |
| Log | `%LOCALAPPDATA%\MathcadVCS\log.txt` |

Set the `MATHCADVCS_DATA` environment variable to use a different data folder (handy for testing).

`settings.json` keys: `PollSeconds` (5), `AutoSnapshotSeconds` (120), `MaxVersionsPerFile` (500; only automatic
snapshots are pruned), `AutoSnapshotPaused`, `MathcadDir`, `HistoryDir`.

## Known limitations

- **Mathcad's "unsaved changes" prompt.** Saving a snapshot clears Mathcad's dirty flag, and its automation API has no
  way to set it back. Your next edit re-arms the prompt. If you close a sheet *without editing after a snapshot*,
  MathcadVCS catches it and offers to restore, since the snapshot already holds exactly what was on screen. Detection
  runs once per poll (5 s by default), so an edit-and-close inside one poll interval can be missed; the snapshot is
  still in the history either way.
- **Snapshotting a sheet that crashes Mathcad on save.** A snapshot is a save, so it could trigger the same crash.
  It writes to a private folder, so your file is safe, but unsaved in-memory work could be lost just as with Ctrl+S.
  Pause auto-snapshots from the tray menu while working on a sheet you know is unstable.
- **Digest checks.** A digest mismatch is shown as a warning, not as corruption: some files Mathcad opens fine
  (including templates it ships) don't match. A mismatch raises an alert only when that file's previous save matched.

See [docs/FINDINGS.md](docs/FINDINGS.md) for how Mathcad 15's automation interface and file format were worked out.

## Layout

```
src/MathcadVCS.Core   validation, digest, history store, restore (no Windows/COM dependencies; unit-tested)
src/MathcadVCS.App    tray app: COM bridge to Mathcad, poll loop, history window
tests/                xUnit tests (schema tests use the local Mathcad install when present)
```
