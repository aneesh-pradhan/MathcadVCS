# Scope: a Microsoft Store release on WinUI 3

Draft, 2026-12-21. The packaging test (phase 0) is done; nothing else is built yet. Store rules are from policy version 7.20 (effective October 22, 2026).

## Summary

- **It is technically feasible, and signing can be free.** An individual developer account costs nothing, and Microsoft signs MSIX
  packages itself after certification. No certificate is needed, and users get no SmartScreen warning.
- **Free signing depends on MSIX, not on WinUI 3.** The current WinForms app could go to the Store the same way. WinUI 3 is
  what makes it look and behave like a Windows 11 app.
- **The packaged app works with Mathcad once its data is outside AppData.** With the default folder every full-copy snapshot
  failed, because Mathcad can't see folders an MSIX app creates there. See [Packaging test](#packaging-test).
- **The name is the largest non-technical risk.** "Mathcad" is PTC's product name.

## Accounts and signing

| Route | Cost | Signing |
|---|---|---|
| **Store, MSIX (recommended)** | Free | Microsoft signs it |
| Store, MSI or EXE installer | Certificate needed | We sign the installer and every program file in it |
| Outside the Store, Azure Artifact Signing | About $9.99 a month (individuals: US and Canada only) | We sign; SmartScreen may warn at first |

Registration has to start at <https://storedeveloper.microsoft.com>; other entry points can lead to the older flow with a fee.
It asks for a government ID and a selfie, so only the account owner can do it.

## What the Store's rules mean for this app

| Rule | What to do |
|---|---|
| 10.1.1 and 11.2: names and third-party content | Choose a name that doesn't contain "Mathcad" and describe the app as "for Mathcad 15 worksheets". Don't use PTC's logo or icons, and say it isn't affiliated with PTC. To use "Mathcad" in the name, ask PTC first. |
| 10.2.4: depends on other software | The first line of the description must say that it needs Mathcad 15. |
| 10.1.2, 10.3 and 10.4.1: works, testable, says what is missing | Testers probably won't have Mathcad 15. Without it, the app should say so and still open, show and compare `.xmcd` files. Include a sample history, and a video in the certification notes. |
| 10.2.7: clean uninstall | Say where the history is kept and how to delete it. |
| 10.5.1: privacy | Publish a short policy: sheets stay on the PC, except when the user pushes a Git export. |
| Restricted capability `runFullTrust` | Needed for any desktop app like this one. Explain in the submission that it talks to Mathcad through COM. |

## Technical changes

### Packaging

| Today | In the package |
|---|---|
| History, settings and snapshots in `%LOCALAPPDATA%\MathcadVCS` | A folder outside AppData, such as `%USERPROFILE%\<app name>`. Mathcad can write there, and the history survives an uninstall. |
| Copies opened from history in `%TEMP%\MathcadVCS` | No change: `%TEMP%` was not redirected in the test |
| `HKCU\…\Run` entry | A startup task in the manifest, which the user can also switch off in Windows Settings |
| `install.ps1`, `uninstall.ps1` | Not needed in the Store version |
| Needs the .NET Desktop Runtime | .NET is included in the package |

There is a setting that turns the AppData redirection off (`unvirtualizedResources`), but Microsoft says it is meant for certain
PC games and not for other uses. Relying on it risks rejection.

Current users need a one-time move of their history to the new folder. It should copy, check every version, and only then offer
to delete the old folder. The two editions must never record at the same time; the existing single-instance check can cover that
if both keep the same names.

### Packaging test

The current app, built from `1842d1a` with separate test folders, was put in an MSIX (55 MB with .NET included), registered in
developer mode on Windows 11 build 26300, and used with throwaway sheets in Mathcad 15 (14.1.5.594).

| Check | Data in AppData (today's default) | Data in the user folder |
|---|---|---|
| Find the running Mathcad, read equations and errors, mark a sheet as unsaved | Works | Works |
| Full-copy snapshot | **Fails**: "Unable to write to …". The app takes a save-free snapshot instead and shows no warning. | Works |
| Save-free snapshot | Works | Works |
| Mathcad opens a copy | **Fails**: "contains an invalid path", and Mathcad waits on that message | Works, also from `%TEMP%` |
| Notice a crash and reopen the sheet with its unsaved equations | Not tested | Works; the reopened Mathcad runs outside the package |
| Export to Git | Not tested | Works |
| After uninstalling | **The data is deleted** | The folder stays |

The startup task could be turned on and off from the app. Not covered: a signed package installed from the Store, signing in to
Windows with the startup task on, a Store update while the app runs, and ARM64.

### WinUI 3

About 1,700 of the 6,200 lines under `src` are WinForms UI and would be rewritten. `MathcadVCS.Core`, the Mathcad COM bridge and
the snapshot service hold the rest and should carry over with small changes.

| Part | Windows 11 version |
|---|---|
| History window | Mica background, a worksheet list, a version list and a details pane; dark mode, high contrast and per-monitor scaling |
| Side-by-side comparison | The web reader page inside the window (WebView2) instead of in the browser |
| Balloon tips | Windows notifications with buttons, such as "Open the recovered copy" |
| Settings, labels, Git export | A settings page and dialogs in the same window |
| Tray icon | I found no tray icon in the Windows App SDK. Use the `H.NotifyIcon.WinUI` package or a small wrapper around the Windows function. |
| Message boxes on a crash or unsaved work | A window that comes to the front, since these must not be missed |

Requiring Windows 11 (build 22000) keeps this simple but drops Windows 10 users.

## Phases

Each phase ends in something that can be checked before going on.

0. **Packaging test.** Done on 2026-12-21; see [the results](#packaging-test).
1. **Name, account and listing basics.** Choose the name, register the account, reserve the name, publish the privacy policy.
2. **New data folder and migration.** In Core, with unit tests. This also helps the current edition.
3. **WinUI 3 app.** Start with the tray icon and history window, then settings, labels, Git export and notifications. Keep the
   WinForms app until the new one does everything it does.
4. **Use without Mathcad.** Opening, viewing and comparing sheets, the sample history, and the "Mathcad 15 not found" message.
5. **Release.** x64 and ARM64 packages built in GitHub Actions, Microsoft's certification kit, a private test release, then
   public. Check that a Store update restarts the tray app and never interrupts a snapshot.

## Decisions needed

1. **Name.** Recommended: a new name without "Mathcad" in it.
2. **Windows 11 only?** Recommended: yes, as you asked for a Windows 11 app. The current edition stays available for Windows 10.
3. **Free or paid?** Recommended: free.
4. **License.** The repository is public but has no license, so by default nobody else may reuse the code. Choose one before the
   release, or keep it that way on purpose.

## Not verified

- The points listed as not covered under [Packaging test](#packaging-test).
- Whether certification accepts an app that depends on Mathcad 15. The policy allows it if disclosed; the decision is the
  reviewers'.
- The trademark points are a reading of the Store's policy, not legal advice.

## Sources

- [Microsoft Store Policies 7.20](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies)
- [Code signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)
- [Free registration for individual developers](https://learn.microsoft.com/en-us/windows/apps/publish/whats-new-individual-developer)
- [How MSIX redirects AppData and the registry](https://learn.microsoft.com/en-us/windows/msix/desktop/flexible-virtualization)
- [App capabilities, including the restricted ones](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/app-capability-declarations)
- [H.NotifyIcon.WinUI](https://www.nuget.org/packages/H.NotifyIcon.WinUI)
