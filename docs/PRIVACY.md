# XmcdHistory privacy policy

Last updated: December 22, 2026

XmcdHistory keeps a version history of your Mathcad 15 worksheets **on your own PC**. The developer doesn't receive your
worksheets or any other information from the app. It has no account, no ads and no analytics.

This policy covers XmcdHistory and MathcadVCS, its edition for the classic Windows desktop.

## What the app uses and stores

To do its job, the app reads the worksheets you open in Mathcad 15, the files Mathcad puts in its autosave folder, and
worksheet files you choose to view or compare. A worksheet can contain personal information, such as your name in a heading,
and its file path often contains your Windows user name.

It stores the following on your PC, normally in the `XmcdHistory` folder in your user folder
(`%USERPROFILE%\XmcdHistory`):

| What | Contents |
|---|---|
| Version history | Copies of your worksheets, with the time, file path, Mathcad's document ID, the results of file checks, equation errors, and labels you add |
| Settings | Your choices, including the folders you selected |
| Log | What the app did and any errors, including worksheet names and paths. The log starts over at about 2 MB, and one older log is kept. |

You can choose another folder for the version history in the settings.

When you view, compare or open a version, the app writes a copy to the `MathcadVCS` folder in your temporary files. While it
runs, it deletes copies older than 7 days, unless they are open in Mathcad or you worked on them.

The app uses this information only to provide its features: storing, checking, showing, comparing, recovering and exporting your
worksheets.

## What leaves your PC

The app itself sends nothing over the internet. The pages it opens in your browser to show worksheets contain a rule that
blocks network requests.

**Export to Git** is optional and runs only when you start it. It uses the Git program installed on your PC to save versions
in a folder you choose. Those commits contain the worksheets, a list of changed equations, your labels, and the name and email
address in your Git settings. If you also choose to push, Git sends them to the server set up for that folder, such as GitHub.
What happens to them there depends on that server's privacy policy and on who can see the repository. The app doesn't see or
store your Git password.

If you keep the history, or an export, in a folder that another program backs up or syncs, such as OneDrive, that program
handles the copies under its own terms.

**Microsoft** may collect information about installs, usage and crashes of apps from the Microsoft Store, depending on your Windows
settings, and may show developers reports based on it. This is done by Windows and the Store, not by this app, and is covered by the
[Microsoft Privacy Statement](https://www.microsoft.com/privacy/privacystatement).

The developer doesn't sell or share your information, and has none from the app to share.

## Security

The files are protected by your Windows account, like your other documents. The app doesn't encrypt them itself, so anyone who can
open your files can also open the history. Windows device encryption or BitLocker protects them if your PC is lost.

## Your choices

- **See your information:** open the history window, or choose *Open history folder* or *Open log* in the tray menu.
- **Stop automatic snapshots:** choose *Pause auto-snapshots* in the tray menu. Worksheets are still recorded when you open or save
  them, and so are Mathcad's autosave files. Exit the app to stop recording completely.
- **Keep less:** lower the number of versions to keep in the settings. Your saves, manual snapshots and pinned versions are kept.
- **Delete it:** exit the app, then delete the `XmcdHistory` folder in your user folder, any other history folder you chose, and the
  `MathcadVCS` folder in your temporary files (`%TEMP%`). If you used an early version of MathcadVCS, also delete
  `%LOCALAPPDATA%\MathcadVCS`.
- **Uninstalling:** the history stays on your PC when you uninstall the app, so you don't lose work by accident. Delete it as
  described above.

Copies you pushed to a Git server have to be deleted there.

Because your information stays under your control on your PC, you can view, correct, export or delete it at any time without asking the
developer.

## Changes and contact

Changes to this policy are published on this page with a new date. Its earlier versions are in the
[history of this file](https://github.com/aneesh-pradhan/MathcadVCS/commits/main/docs/PRIVACY.md).

Questions? [Open an issue on GitHub](https://github.com/aneesh-pradhan/MathcadVCS/issues). Issues are public, so please don't include
worksheets, logs or personal information.
