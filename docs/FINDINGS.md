# Mathcad 15 internals used by MathcadVCS

Notes from probing Mathcad 15 (it reports version 14.1.5.594) on Windows 11. Nothing here needed patching or memory
access: the automation server and the file format were enough.

## Automation (COM)

- ProgID `Mathcad.Application`, CLSID `{94FBBD40-E791-4e8c-8F21-FA7A724654DA}`, local server `mathcad.exe`.
  It's out-of-process, so a 64-bit client works against 32-bit Mathcad.
- Attach to the running instance with `GetActiveObject` (`oleaut32`). `Marshal.GetActiveObject` is gone in .NET Core;
  see `ComNative.TryGetActiveObject`.
- **Holding any of its objects keeps Mathcad from quitting.** Closing the window then only hides it, and `mathcad.exe` stays
  behind, even for a while after the client has ended. Opening a sheet brings the hidden window back. So `MathcadBridge`
  releases everything after each poll; Mathcad then ends 0.3 s after it is closed, as it does without a client. Releasing
  doesn't close a Mathcad in use, not even one that was hidden and then reopened.
- **Opening a `.xmcd` through Windows can fail when Mathcad is closed.** The file type runs `mathcad.exe /dde` and then sends
  the file name as a DDE message. When Mathcad was slow to start (44 s), the message was lost every time: `ShellExecute`
  reported success, but a hidden Mathcad without a sheet stayed behind. The same happens while Mathcad is starting.
  `mathcad.exe <file>` works, but opens only the first of several files. `WorksheetOpener` therefore starts Mathcad with
  the first file and sends the others once its window is there.
- `Application`, `Worksheets` and `Worksheet` are dual interfaces and work with late binding (`dynamic`).
  Useful members:
  - `Worksheets.Count`, `Item(i)` (0-based), `Open(path)`
  - `Worksheet.Name`, `FullName` (empty for never-saved sheets), `NeedsSave`, `Save()`, `SaveAs(path, format)`,
    `Close(saveOption)`, `Regions`
- `IMathcadRegion`, `IMathcadRegion2` and `IMathInterface` are **vtable interfaces derived from IDispatch, not dual**,
  so late binding can't see their members. `MathcadInterfaces.cs` declares them with IIDs and member order read from
  `automation.tlb`.
  - `IMathcadRegion2.MathInterface.XML` gives a math region's content as XML, read live and **without saving**.
  - `HasError` and `ErrorMsg` report Mathcad's error state for the region. Verified live: `bad := nope + 1`
    gives `HasError = true`. `ErrorMsg` is not the on-screen text but tab-separated tokens,
    `bad_variable\tdoc_mc_nope\tdoc_mc_nope\t\tvalue_zone\t`: an error code, then its arguments prefixed
    `doc_mc_`, then a `*_zone` marker. `RegionErrorText` turns this into "undefined variable: nope".
  - The flag is set only after Mathcad evaluates the region, so MathcadVCS keeps scanning for 30 s after each edit
    or snapshot instead of only at snapshot time.
  - Saved files record errors too: `<math error="This variable is undefined." …>`.
  - `IMathcadRegion3.ToString()` returns E_NOTIMPL.
- Region positions: automation `X`/`Y` are the region's top-left in pixels at 96 DPI; the file's `left`/`top` are in
  points, so points = pixels × 0.75 (checked: (128, 1044) px ↔ left 96, top 783).
- Building a worksheet without saving (save-free snapshots, `LiveExtract.cs`): `IMathInterface.XML` is exactly the
  content of a region's `<math>` element, so equations read live can replace the math regions of a stored file. Mathcad
  opened such files with every equation in place, provided two details are right:
  - Vertical placement follows `align-y` (the baseline), not `top`. A region without `align-y` opened at y = −12.
    Mathcad writes `align-y = top + 9` for a one-line equation. Horizontal placement follows `left` when `align-x` is
    absent.
  - `<rendering>` (a cached picture of the equation in `<binaryContent>`) is optional; Mathcad redraws math itself.
    Pictures of replaced equations are dropped as stale.
- Enum values (`automation.tlb`):
  - `MCFileFormat`: `mcXMCD = 20`, `mcXMCDZ = 21`
  - `MCSaveOption`: `mcSaveChanges = 0`, `mcPromptToSaveChanges = 1`, `mcDiscardChanges = 2`
  - `MCRegionType`: text 0, math 1, bitmap 2, metafile 3, OLE 4, include 5
- `Worksheet.SetValue`, `Recalculate` and setting `MathInterface.XML` do **not** mark a sheet dirty.

### `SaveAs` behaves like "save a copy"

Tested on a named, dirty worksheet:

- The target file is written (about 40 ms for a small sheet).
- The document keeps its original `Name` and `FullName`, and the window title doesn't change.
- The original file on disk is untouched (same bytes and timestamp).
- **Side effect:** `NeedsSave` becomes `false`, and the public API can't set it back.
- **After that, File › Save does nothing** until the next edit: Mathcad skips saving a sheet it thinks is unchanged, and
  so does automation `Save()`. Checked with a sheet edited, copied with `SaveAs`, then saved: the edit was in the copy and
  not in the sheet's own file. Mathcad also closes the sheet without asking.
- **The fix is `IWorksheetPrivate.IsModified`**, from `automationprivate.tlb`: the same flag, but writable. The interface
  is registered with the type library marshaler, so it works from another process. It derives from IUnknown, and its
  first member is `SetDocument`, so an off-by-one declaration would call something dangerous. `SaveCopy` sets it to 1
  after `SaveAs` if the sheet was unsaved before. Verified live, on saved and never-saved sheets: `NeedsSave` is true
  again, File › Save writes the edit, and File › Close asks to save.
  - It reads back as 0 or -1 whatever was set, so it can't tell a sheet edited since the snapshot from one that wasn't.
    The service copies again and drops the duplicate, and then waits for keyboard or mouse input before the next copy.
- **Side effect:** the open document takes on the copy's new document ID, and its next real save writes that ID to the
  sheet's own file.

This is the basis of auto-snapshots and of the close-guard in `SnapshotService`.

## File format (`.xmcd`)

- UTF-8 XML without a BOM, CRLF line endings, root `<worksheet version="3.0.3"
  xmlns="http://schemas.mathsoft.com/worksheet30">`.
- Schemas ship in `<Mathcad>\schema\` (`worksheet30.xsd` imports `math30.xsd`, etc.).
  Validating with `XmlSchemaSet.Add("http://schemas.mathsoft.com/worksheet30", worksheet30.xsd)` works offline.
- Mathcad is stricter than its schemas. A text style's `<inlineAttr>` without `font-charset` passes, but Mathcad then
  refuses the sheet ("not a valid Mathcad XML worksheet"). The message can take several seconds to appear.
- Every save writes `<?validation-md5-digest HEX?>` on line 2. **HEX = MD5 of the file text with that line (and its
  line break) removed.** This was confirmed on fresh Mathcad 15 saves. However, 4 of 9 templates Mathcad ships
  (`template\EN\*.xmct`) and PTC's diff-tool test files (worksheet format 2.0.2) do not match, and Mathcad opens them
  fine. So a mismatch is treated as a warning, not as corruption.
- **Binary items.** Plots and pictures keep their content in `<binaryContent>` at the end of the file:
  `<item item-id="N" content-encoding="gzip|none">` holding base64. Regions point to items by `item-idref`, and the
  numbers change between saves, so the diff compares the items' (decompressed) bytes, never the numbers. The gzip
  header holds a timestamp, so equal plots can differ in compressed bytes.
  - A plot is `<plot item-idref="N"/>`: an undocumented binary (gzip) blob, decoded below under "2D plot items".
  - A picture is `<picture>` holding one of `<png>`, `<jpg>` or `<metafile>` (WMF), each pointing to an item.
  - Most regions also have `<rendering item-idref="N"/>`: a PNG of the region as Mathcad last drew it. For a plot,
    this is the picture shown before/after in the history window.
- Mathcad refused to open shipped Resource Center sheets through `Worksheets.Open` ("missing or invalid"); after the
  suspend tests (see "Busy versus hung") it refused every file, so treat a long-running test session's Mathcad as suspect.
- `<identityInfo>` (revision, versionID, parentVersionID) changes on every save, even with no edits. The history store
  ignores it, along with the digest line, when deciding whether a version is a duplicate.
- `<identityInfo><documentID>` identifies the document, which lets history follow a renamed or moved sheet
  (`HistoryStore.TrackOpened`). Checked live:
  - A real save (`Save()`, Ctrl+S) writes the open document's ID, and a file copy made in Explorer keeps it.
  - A copy written by automation `SaveAs` gets a fresh ID, **and the open document takes it over**: the next save writes
    the snapshot's ID to the sheet's own file. So a sheet's ID changes over its life. The history store records the ID
    of every version and recognizes a sheet by any of them. Save-free snapshots don't count, as theirs may be the blank
    template's. A never-saved sheet got a new ID at its first copy and kept it for the next one.
  - An autosave carries the open document's current ID.
  - Each new sheet from the default template gets its own ID.
  - Across the 710 shipped sample sheets every ID is unique except the all-zero ID in 11 older sheets, which marks no
    document.
  - `parentVersionID` stays all zeros, so it can't be used to chain versions.
  - Not checked: whether the UI's File › Save As keeps the ID. Either way the result is a new history, marked as a copy
    if the ID is kept.

### Busy versus hung

Tested with a throwaway sheet looping 400 million times (about 50 s of computing) and by suspending the Mathcad
process to simulate a hang:

- **During a long calculation Mathcad is not "hung".** Started from Mathcad's own UI (Ctrl+F9), it kept pumping
  messages: `Process.Responding` stayed true for the whole run and every automation call was answered within the
  poll. A calculation forced by an automation call (`GetValue` on an uncalculated result) runs inside that call
  instead.
- **Opening a sheet through automation does not calculate it.** `Worksheets.Open` returned in about 1 s; the results
  were computed only when something asked for them.
- **A call into a hung Mathcad blocks until it recovers.** The COM message filter only sees calls Mathcad *rejects*; a
  frozen Mathcad neither answers nor rejects, so one poll sat in a single call for 206 s. Hang detection therefore
  runs on its own watchdog thread, never on the thread that calls Mathcad.
- **`Process.Responding`** sends the window a message with a 5 s timeout. Once Windows has flagged the window as hung,
  later checks return false at once.

## Other

- **Mathcad's own autosave** is a preference (Tools › Preferences › Save, *Autosave every N minutes*), kept in
  `HKCU\Software\Mathsoft\Mathcad 14\AppSettings` as `AutoSave` (0 or 1) and `AutoSaveInterval` (ms). It was off on the PC
  this was tested on. Watched with it set to 1 minute:
  - It writes to `%APPDATA%\Mathsoft\Mathcad\14\Autosave`, only sheets with unsaved changes. The first files took over
    3 minutes to appear, after another edit; from then on they came every minute, without further edits.
  - A saved sheet's file is named after its full path, `#C` for ":", `#S` for "\", `#D` for "." and `##` for "#":
    `C#C#Shw#Shw ##3#Dxmcd.xmcd` is `C:\hw\hw #3.xmcd`. Spaces and `( ) & _ +` are written as they are. A never-saved
    sheet's is `document2.xmcd` for Untitled:2.
  - The files are complete, with a correct digest, but have no `<rendering>` pictures. Otherwise an autosave and a
    snapshot of the same state differ only in item numbers and `<identityInfo>`.
  - Closing the sheets through automation left the files there. So did killing Mathcad, and on its next start Mathcad
    did not offer them.
- `<Mathcad>\DiffTool\xmcddiff.exe` ("Mathcad Worksheet Compare") accepts two file paths as arguments and opens them
  left and right.

## 2D plot items

Worked out from the 777 X-Y and polar plots in the sheets Mathcad ships, checked against their stored pictures, and read
by `PlotReader`. All of them parse completely. The item holds no plotted data, only what to plot and how.

- **Encoding.** Little-endian. A *number* is one byte up to 0x3F, or two when the first is 0x40–0x7F (6 high bits, then
  the low byte). *Text* is a number (length), then characters: UTF-16 if the tree version is 0x1A or later, else one byte
  each. A *class header* is the name (length first), int32 version, two bytes, int32 object number.
- **Order.** `eqRegion` and its base classes (the region's position on the page in pixels, and its id; skipped, or a plot
  that only moved would look changed), the expression `tree`, then its graph node's trailer:
  `d2_graph_format`, `graphData`, `axisFormat`, `trace2D`, and in newer files `NumericalFormat` (not read).
- **Tree.** After `tree`: int32 version, two bytes, int32 node class number. A node is int32 operator, flags byte, parent's
  number, children, trailer. Each child is preceded by its number (they count up by one) and the node class number.
  - Flags: 0x80 last child, 0x40 not the last, 0x20 has text, 0x10 the text is a number, 0x02 computed by Mathcad (an
    automatic axis limit) rather than typed.
  - Leaves (operator 0x0F..): two zero bytes, then if there is text its size, a byte for numbers, the text; then a zero
    byte. `_n_u_l_l_` is an empty placeholder; 0x0F5A is a string.
  - Operators: 700D root, 4013 wrapper around some graphs, C119 graph, C19F pair, C30A comma list, 708E parentheses,
    CE12 function call, 4B95 negate, C789 +, C788 −, CA06 ×, FB07 ÷, FC05 and CC05 power, 7B9A √, 7B9D absolute value,
    FD04 subscript, FD34 column, 8CB1 vectorize, 8CB3 transpose, C528 >, C529 <, F924 derivative, CC52 postfix, C130
    matrix (elements last to first). Others are unknown; the reader then gives up on the expressions only.
  - 4B95, 7B9A, 7B9D, 708E, 700D and 4013 have a zero byte before their child. The trailer is one byte, except 7B9D
    (five) and C130 (four bytes, rows, columns, one byte).
  - Shape: graph(pair(y axis, second y axis), x axis), or graph(r axis, θ axis) for polar. An axis is
    pair(pair(pair(upper, lower), pair(marker, marker)), expressions).
- **Axes**, in the order x, y, second y (polar: r, θ): flags (0x01 logarithmic, 0x02 grid lines, 0x04 numbered, 0x08
  autoscale, 0x10 markers, 0x40 automatic grid), three int32 (the last is the number of grids), label, grid color,
  marker color. The title follows the last axis.
- **Traces**: line (0 none, solid, dot, dash, dadot), RGB color (a palette index before version 2), then a byte whose bits
  0–4 mean "default, left out" for symbol, type, line weight, symbol weight and legend label. Types: lines, points,
  error, bar, step, draw, stem, solid bar. Symbols: none, x, +, box, diamond, circle, 6 (never seen; presumably
  triangle), solid box, solid diamond, solid circle, solid triangle.
- **Changed data.** If a plot's data changes but its limits don't (all typed, say), the item stays the same and only the
  stored picture differs. **One Mathcad redraws the same data to identical bytes**: after a recalculation, at another
  zoom and after reopening. Of 75 plots (50 2D, 25 3D) in sample sheets recalculated and saved twice, 67 were identical;
  the other 8 are in a Monte Carlo sheet whose random data really changes. But all 75 differed from the pictures in the
  shipped files, which another computer drew.
  - So the diff first checks whether one Mathcad drew both versions, by the pictures of equations and text that didn't
    change. In 30 sheets either all of these matched or none did; the diff asks for three quarters. If so, a different
    plot picture means different data, including data read from a file.
  - Otherwise a plot is listed only if something it uses also changed: a definition, or a component (whose `<inputs>` and
    `<outputs>` name its variables), directly or through other definitions.
  - Not detected: changes seen through a save-free snapshot, which carries the old picture over, or through an autosave,
    which has none. They show in the comparison of two versions that have pictures.
- **Region size.** Mathcad changes a plot region's width by itself: with the zoom the sheet is saved at (343.5 → 352.5 pt at
  50%, same picture) and with the width of the axis numbers (343.5 → 339 pt). The diff calls a plot resized only if its
  picture has another size in pixels and a side changed by more than 5%.

## 3D plot items

Worked out from 232 plots in the sheets Mathcad ships, checked against their stored pictures, and read by `Plot3DReader`.
All of them parse to the last byte.

- **Region.** `<component>` with `clsid-buddy` (or `clsid`) 013500E0-1122-11DB-9380-000D56C6051A, or
  62E334B8-FDDA-4B2B-9BB4-48DEF95F2AF1 in sheets from older versions. What is plotted is ordinary math in `<inputs>`:
  one expression, a `sequence`, or a one-row `matrix` with an empty slot.
- **Item.** The region's position and id, then an OLE compound file whose `Contents` stream holds the settings. Same
  layout for both classes. Little-endian; every part starts with uint16 1 and 9 (*v* below). *Text* is an MFC string: a
  length byte and one byte per character, or FF FE FF, length and UTF-16.
- **Head:** v, size (two int32), 26 constant bytes, five doubles (three view angles in radians, viewing distance, zoom),
  border flag, equal scales flag, one byte, two RGBA colors, one byte, title, 15 bytes. Then v, axis style (0 perimeter,
  1 corner, 2 none), five bytes, box flag, one byte.
- **Axes**, in the order y, z, x: v, flags (first: numbers shown; last: automatic limits), label, five uint16 (grids and
  weights), int32 axis number, two bytes, typed limits, limits from the data (doubles), one byte.
- **Then** three back planes (68 bytes each), seven light slots (0, or 1 and 28 bytes), int32 number of plots.
- **Each plot:** v, 30 bytes (colors, scales), uint16 type (0 surface, 1 contour, 2 data points, 3 vector field, 4 bar,
  5 patch), uint16 1, two int32 of drawing flags (not decoded), float size, six floats (extent of the data), 12 bytes,
  uint16 colormap, 28 bytes, QuickPlot flag and if set four doubles (ranges) and two uint16 (points) and two bytes, then
  the colormap's name (often empty).
- **Colormaps:** 0 Rainbow, 1 Grayscale, then the `cmaps` folder in alphabetical order. Seen: 0–4 and 8; 3 (Fire) and 8
  (Royal) are confirmed by their stored names, the rest is inferred.
- **Not itemized:** drawing flags (wireframe or filled, line and point style), colors, lights, back planes. A change to
  only these is reported as "other plot settings changed".
