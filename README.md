# MathcadVCS

A safety net for **Mathcad 15**: automatic snapshots, a version history for every worksheet, and a warning when a
save comes out corrupted.

Mathcad 15 can crash or write a broken file when it saves a sheet containing an expression it can't handle, and its
own autosave is easy to lose. MathcadVCS runs in the system tray and quietly keeps copies so a bad save never costs you
your work.

## What it does

- **Auto-snapshots.** Every 2 minutes (configurable), each open worksheet with unsaved changes is copied into the history.
  Normally the copy is made by Mathcad itself (`Worksheet.SaveAs` to a private folder), so it is exactly what is on
  screen. Your own file is never touched.
- **Save-free snapshots.** While a sheet has equation errors (the kind of sheet that can crash Mathcad when saved),
  snapshots are taken *without asking Mathcad to save*: every equation is read live and merged into the newest stored
  file, which supplies text, plots and images. They also leave Mathcad's own "unsaved changes" prompt alone. The tray's
  *Snapshot method* menu can make every snapshot save-free, or always use full saved copies.
- **Captures your saves.** Each time a worksheet's file changes on disk, the new file is stored as a version.
- **Detects corrupted saves.** Every stored version is checked: XML well-formedness, Mathcad's XML schema, and the MD5
  digest Mathcad embeds in each file. If a save comes out truncated or invalid, a tray alert tells you and points to
  the last good version.
- **Warns about equation errors as they appear.** While you edit, open sheets are scanned for equations Mathcad flags
  as errors (for example "undefined variable: x"). A new error triggers an immediate save-free snapshot and a tray
  warning that saving may crash Mathcad but your work is backed up. Errors are also listed on each version.
- **Crash recovery.** If Mathcad exits with a crash code, MathcadVCS lists every sheet that had unsaved changes with its
  newest version and offers to open those versions in Mathcad as copies. If Mathcad stops responding for 15 seconds
  (a frozen window, not a long calculation, which Mathcad keeps answering through), a warning says which versions
  are safe.
- **Keeps Mathcad's autosave files.** Anything Mathcad writes to its autosave folder
  (`%APPDATA%\Mathsoft\Mathcad\14\Autosave`) is copied into the history of the sheet it belongs to, unless a version with
  the same content is already there. Mathcad's autosave may be off: turn it on under *Tools › Preferences › Save*.
- **Stays out of Mathcad's way.** Saving a copy makes Mathcad think the sheet itself was saved, so MathcadVCS marks it as
  unsaved again: Ctrl+S and the "Save changes?" prompt work as usual. If that ever fails, MathcadVCS notices when the
  sheet is closed while its newest edits exist only in a snapshot, and offers to write them back.
- **History follows the sheet.** Rename or move a worksheet in Explorer and its history moves with it the next time
  you open it, matched by Mathcad's document ID and identical content. A copy (say, hw3 copied to start hw4) gets its
  own history, marked as a copy of the original. Snapshots of a sheet you hadn't saved yet join its history when you
  first save it.
- **History window.** Double-click the tray icon (or launch MathcadVCS again) to browse versions per worksheet.
  Selecting a version lists what changed since the previous one, equation by equation:

  ```
  1 changed, 1 added · 10 unchanged
  ~ F := m·a   →   F := m·a + 1
  + v := F/m   ⚠ This variable is undefined.
  ```

  Select two versions to compare them instead. Text regions are compared too. Plots and pictures are listed by
  where they are ("plot below “F := m·a”") with what changed. For X-Y and polar plots that is the traces, axis limits
  (typed, or adjusted by Mathcad when the data changed), titles, labels and formatting, e.g. `added trace g(x)` or
  `y limits auto..auto → 0..5`. A plot that is set up the same but drawn from changed data says `the plotted data
  changed`. 3D plots are named by type and content (`surface plot of M`), and changes to their expressions, type, limits,
  title, labels, view, colormap and QuickPlot ranges are listed. For a picture it is whether it was replaced (with its pixel size) or resized. Below the list, each changed
  plot or picture is shown before and after, with the pixels that differ marked in red; click a picture to open it full
  size. From the window you can also:
  - open any version as a copy in Mathcad;
  - **view** a version in your browser, without Mathcad (see [below](#reading-a-sheet-in-a-browser));
  - **compare** two versions side by side in your browser, with every change marked;
  - save a version somewhere else;
  - restore a version over the original (the current file is kept in history first, so you can undo a restore);
  - open two versions in Mathcad's own *Worksheet Compare* tool for a side-by-side view;
  - **label** a version (F2, the *Label…* button or right-click), e.g. "Submitted HW3", and **pin** it so cleanup
    never removes it. New labels are pinned by default. *Only labeled or pinned* hides everything else.
- **Export to Git.** *Export to Git…* in the history window turns a worksheet's history into commits in a Git
  repository of your choice (a new folder is initialized for you). Each version becomes one commit, dated when it was
  made, whose message lists the equations that changed; labeled versions get a tag such as `hw3-Submitted-HW3`.
  By default it exports your saves, the file as first opened, manual snapshots and labeled or pinned versions; it can
  include every automatic snapshot instead. Corrupt versions are never exported. Exporting again adds only newer
  versions, and it can push to the repository's remote (e.g. a private GitHub repo) afterwards. It uses your own
  `git` and its settings (name, email, commit signing). A snapshot stored in another format than its sheet goes into a file of
  its own, such as `lab.xmcdz.xmcd`. The export commits only these files and a `.gitattributes` entry that
  keeps `.xmcd` bytes exact, and needs Git for Windows on PATH.
- **Settings window.** *Settings…* in the tray menu or the history window sets the snapshot interval, how often
  Mathcad is checked, the snapshot method, equation-error warnings, how many versions to keep, the history folder, Mathcad's install and
  autosave folders, and starting with Windows. Changes apply at once, except a new history or Mathcad folder, which
  takes a restart (offered on OK). Lowering the version limit says how many old automatic snapshots it would remove,
  and asks whether to remove them now or as each worksheet next changes.
- **Compact storage.** Versions are stored gzip-compressed (byte-for-byte identical when read back), typically at a
  quarter of their size, so the default limit is 2000 versions per worksheet. Versions from older builds are compressed
  in the background at startup.

## Requirements

- Windows, with Mathcad 15 installed (default path `C:\Program Files (x86)\Mathcad\Mathcad 15`).
- .NET 10 SDK to build. Running a published build needs the .NET 10 Desktop Runtime.
- Worksheets saved as `.xmcd` (Mathcad 15's default). `.xmcdz` sheets are snapshotted and checked too. Legacy binary
  `.mcd` files are versioned but can't be checked for integrity. Snapshots of `.mcd` sheets, and save-free snapshots of `.xmcdz`
  sheets, are stored as `.xmcd`: save them as a copy, as they can't be restored over the original.

## Build and run

```powershell
dotnet build
dotnet test
.\src\MathcadVCS.App\bin\Debug\net10.0-windows\MathcadVCS.exe
```

Every push to `main` and every pull request is also built and tested by GitHub Actions
(`.github/workflows/tests.yml`). Mathcad isn't installed there, so the tests that use its files are skipped; run
`dotnet test` on a PC with Mathcad 15 to include them.

The Microsoft Store package of XmcdHistory is built by `scripts/package.ps1`, or on GitHub under *Actions > Store package >
Run workflow* (`.github/workflows/store-package.yml`), which keeps the `.msixupload` file with the run for 30 days.

A standalone build:

```powershell
dotnet publish src/MathcadVCS.App -c Release -r win-x64 --self-contained false -o publish
```

The tray menu has "Start with Windows" to launch it at login. MathcadVCS and its WinUI 3 edition share this setting:
turning it on in one turns it off in the other.

To install for everyday use, run:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

It publishes a Release build to `%LOCALAPPDATA%\Programs\MathcadVCS`, registers it to start with Windows, and
starts it. Rerun it after pulling changes to update the installed copy; version history is kept.

To uninstall, use *Settings > Apps > Installed apps* in Windows, or run `.\scripts\uninstall.ps1` the same way. It
removes the program, its start-with-Windows entry and its entry in the apps list, and asks whether to keep your version
history and settings (the default) or delete them permanently. A history folder you chose elsewhere in *Settings…*
is never deleted, nor are copies opened from history (`%TEMP%\MathcadVCS`). `-Quiet` asks nothing and keeps the history;
`-Quiet -DeleteHistory` deletes it.

## Reading a sheet in a browser

[web/index.html](web/index.html) is a demo that shows a worksheet without Mathcad. Open the file in a browser and drop a
sheet on it: `.xmcd`, `.xmcdz`, or a stored version (`.xmcd.gz`). It is one page with no dependencies, and its security
policy blocks all network requests, so a sheet can't leave the browser.

*View in browser* in the history window opens a version in this reader: it writes a copy of the page with the sheet inside to
`%TEMP%\MathcadVCS`, where it is deleted after 7 days. With two versions selected the button becomes *Compare in browser*
(for one version, right-click it and choose *Compare with previous in browser*). The older version is on the left and the
newer on the right, with added regions green, removed ones red and edited ones yellow. Both sides scroll together, and
clicking an entry in the list of changes goes to it. Regions that only moved are listed but not colored. Sheets in the
older Mathcad 12 and 13 formats can be viewed but not compared.

- Text, equations and pictures are laid out where Mathcad put them, and areas open and close. Equations are typeset
  from the sheet's XML, or can be shown as Mathcad drew them.
- The side list searches the whole sheet and can show only the equations with errors.
- Clicking a variable marks where it is defined and used.

It shows the results stored in the sheet and never recalculates. Plots, components and large result tables are Mathcad's
stored pictures. Pictures stored only as Windows metafiles are left out with a note.

## Where things are stored

| What | Where |
|---|---|
| Versions | `%USERPROFILE%\XmcdHistory\history\<sheet>_<hash>\versions\` (`.xmcd.gz`; open them from the history window, or decompress with any gzip tool) |
| Version index | `...\index.jsonl` (one JSON line per version) |
| Settings | `%USERPROFILE%\XmcdHistory\settings.json` |
| Log | `%USERPROFILE%\XmcdHistory\log.txt` |

Older builds kept these in `%LOCALAPPDATA%\MathcadVCS`. The first start of a newer build copies everything to the new folder and
checks each file against the original. The old folder is left as it was; delete it when you like. If copying fails,
MathcadVCS keeps using the old folder and tries again at its next start.

The app sends nothing over the internet itself; only a Git export you choose to push leaves the PC. See the [privacy policy](docs/PRIVACY.md).

Set the `MATHCADVCS_DATA` environment variable to use a different data folder (handy for testing).

Everything below can be changed in the *Settings…* window; `settings.json` keys: `PollSeconds` (5), `AutoSnapshotSeconds` (120), `MaxVersionsPerFile` (2000; only unpinned automatic
snapshots and autosave copies are pruned), `AutoSnapshotPaused`, `SnapshotMethod` (`Auto`, `SaveCopy` or `SaveFree`),
`WarnOnEquationErrors` (true), `MathcadAutosaveDir`, `MathcadDir`, `HistoryDir`.

## Known limitations

- **Mathcad's "unsaved changes" flag.** Marking a sheet as unsaved again after a full-copy snapshot relies on a private
  Mathcad interface. If it isn't available, Ctrl+S does nothing after a snapshot until your next edit, and Mathcad closes
  the sheet without asking; the log then says `Could not mark … as unsaved again`. The snapshot still has everything.
  Choose *Always save-free* in the tray's *Snapshot method* menu if you see that.
- **Snapshotting a sheet that crashes Mathcad on save.** A full-copy snapshot is a save, so it could trigger the same
  crash. That is why sheets with equation errors get save-free snapshots instead. A sheet that crashes on save without
  showing any error would still be saved normally; choose *Always save-free* in the tray menu for such a sheet.
- **What a save-free snapshot covers.** Equations are current; text, plots, images and the positions of non-equation
  regions come from the newest stored file (your last save or the last full snapshot), so a plot drawn from changed
  equations can keep its old picture and not be listed as changed. A new equation's width is
  estimated until Mathcad lays it out. Math typed inside a text region is not read live.
- **Crash detection** relies on Mathcad's exit code. A crash that Windows reports with exit code 0 would look like a
  normal exit; Mathcad's own close prompt and the unsaved-work check still apply then.
- **Digest checks.** A digest mismatch is shown as a warning, not as corruption: some files Mathcad opens fine
  (including templates it ships) don't match. A mismatch raises an alert only when that file's previous save matched.

See [docs/FINDINGS.md](docs/FINDINGS.md) for how Mathcad 15's automation interface and file format were worked out.

## Layout

```
src/MathcadVCS.Core   validation, digest, history store, restore (no Windows/COM dependencies; unit-tested)
src/MathcadVCS.App    tray app: COM bridge to Mathcad, poll loop, history window
src/XmcdHistory       the same app on WinUI 3, in progress: tray icon, history window, settings, Git export and notifications so far. Without Mathcad it can show and compare worksheet files and a sample history; shares the COM bridge and poll loop
scripts/              install.ps1 and uninstall.ps1 for MathcadVCS; package.ps1 builds the Microsoft Store package of XmcdHistory (x64 and ARM64)
web/index.html        worksheet reader for the browser (demo, with a sample sheet built in)
tests/                xUnit tests (those that need a local Mathcad install are skipped without one)
```
