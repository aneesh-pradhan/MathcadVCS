# Mathcad 15 internals used by MathcadVCS

Notes from probing Mathcad 15 (it reports version 14.1.5.594) on Windows 11. Nothing here needed patching or memory
access: the automation server and the file format were enough.

## Automation (COM)

- ProgID `Mathcad.Application`, CLSID `{94FBBD40-E791-4e8c-8F21-FA7A724654DA}`, local server `mathcad.exe`.
  It's out-of-process, so a 64-bit client works against 32-bit Mathcad.
- Attach to the running instance with `GetActiveObject` (`oleaut32`). `Marshal.GetActiveObject` is gone in .NET Core;
  see `ComNative.TryGetActiveObject`.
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
  - The flag is set only after Mathcad evaluates the region. A snapshot taken right after the user leaves an
    equation can therefore miss its error; the next snapshot reports it.
  - `IMathcadRegion3.ToString()` returns E_NOTIMPL.
- Enum values (`automation.tlb`):
  - `MCFileFormat`: `mcXMCD = 20`, `mcXMCDZ = 21`
  - `MCSaveOption`: `mcSaveChanges = 0`, `mcPromptToSaveChanges = 1`, `mcDiscardChanges = 2`
  - `MCRegionType`: text 0, math 1, bitmap 2, metafile 3, OLE 4, include 5
- `Worksheet.SetValue` and `Recalculate` do **not** mark a sheet dirty.

### `SaveAs` behaves like "save a copy"

Tested on a named, dirty worksheet:

- The target file is written (about 40 ms for a small sheet).
- The document keeps its original `Name` and `FullName`, and the window title doesn't change.
- The original file on disk is untouched (same bytes and timestamp).
- **Side effect:** `NeedsSave` becomes `false`. There's no API to set it back.

This is the basis of auto-snapshots and of the close-guard in `SnapshotService`.

## File format (`.xmcd`)

- UTF-8 XML without a BOM, CRLF line endings, root `<worksheet version="3.0.3"
  xmlns="http://schemas.mathsoft.com/worksheet30">`.
- Schemas ship in `<Mathcad>\schema\` (`worksheet30.xsd` imports `math30.xsd`, etc.).
  Validating with `XmlSchemaSet.Add("http://schemas.mathsoft.com/worksheet30", worksheet30.xsd)` works offline.
- Every save writes `<?validation-md5-digest HEX?>` on line 2. **HEX = MD5 of the file text with that line (and its
  line break) removed.** This was confirmed on fresh Mathcad 15 saves. However, 4 of 9 templates Mathcad ships
  (`template\EN\*.xmct`) and PTC's diff-tool test files (worksheet format 2.0.2) do not match, and Mathcad opens them
  fine. So a mismatch is treated as a warning, not as corruption.
- `<identityInfo>` (revision, versionID, parentVersionID) changes on every save, even with no edits. The history store
  ignores it, along with the digest line, when deciding whether a version is a duplicate.

## Other

- Mathcad's own autosave folder is `%APPDATA%\Mathsoft\Mathcad\14\Autosave`; it was empty after a normal save.
- `<Mathcad>\DiffTool\xmcddiff.exe` ("Mathcad Worksheet Compare") accepts two file paths as arguments and opens them
  left and right.
