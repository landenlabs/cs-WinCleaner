---
title: Privacy Policy
---

# WinCleaner Privacy Policy

**Effective date:** December 23, 2026
**Publisher:** LanDen Labs

WinCleaner is a free Windows desktop utility that finds and removes temporary files, broken
environment variable entries, leftover Microsoft Store app folders, broken shortcuts, and startup
entries and services whose program is gone. It also lists the items on your taskbar. This policy explains what the app reads, what leaves your computer, and what
is stored.

## Summary

- WinCleaner has **no accounts, no ads, no analytics, no telemetry, no tracking and no crash
  reporting**.
- It is **free**. There are no fees, subscriptions or in-app purchases.
- LanDen Labs **does not collect, receive or store any of your data**. There is no WinCleaner server.
- The app **makes no internet connections**. Everything it shows is read on your PC and
  shown only to you.

## Information the app reads on your PC

To find what can be cleaned, WinCleaner reads, locally:

- **Temporary and cache folders** (Windows and user temp, crash dumps, logs, the Recycle Bin, and
  browser, Teams, VS Code, npm, NuGet, pip and Yarn caches): file and folder **names**, **sizes**,
  **attributes** and **dates**.
- **Google Chrome and Chromium data folders**: the names, sizes and dates of the files that hold caches, history,
  cookies, sessions and site data. The history, cookies and site data themselves are **not opened**. WinCleaner reads
  two Chrome settings files, `Local State` and `Preferences`, only for profile names and download folders.
- **Recent downloads**: names, sizes and dates of files added to your download folders in the last 6 hours.
- **Environment variables** (user and system), such as `PATH`, to find duplicate, blank or missing
  entries.
- **Installed Microsoft Store packages**, from Windows' package lists and the AppX registry, and the
  folders in `C:\Program Files\WindowsApps`.
- **Startup entries and services**: the Windows registry `Run` / `RunOnce` keys, Startup-folder
  shortcuts, Task Manager startup settings, and service and driver entries, to check whether the
  program each one points to still exists.
- **Shortcuts** on the desktop and in the folders you add in **Settings**, to check whether each
  target still exists.
- **Taskbar items**: pinned items, the titles of open windows, notification area icons, and the
  program path and start time of the programs they belong to. This list is only shown, never saved.

The app **does not open or read the contents of your documents or other files**. It looks only at
names, sizes, attributes, dates, shortcut targets and the two Chrome settings files above. What it finds is shown in the app and is **not
sent to LanDen Labs or anyone else**.

## Network activity

WinCleaner doesn't connect to the internet, and it doesn't check for updates. It reads from your local
network only if you add a network folder in **Settings**, or if an item it checks is on a mapped
network drive.

## Actions you choose to take

WinCleaner changes your PC only when you click **Clean selected** and confirm:

- **Temporary files** are deleted directly and **do not go to the Recycle Bin**. Emptying the
  Recycle Bin removes its contents for good.
- **Chrome traces** you select are deleted directly, with no backup. Removing cookies or site storage signs you out of
  websites. Chrome sync and your Google account are not changed.
- The **DNS, ARP and NetBIOS caches** are cleared with the Windows tools `ipconfig`, `netsh` and `nbtstat`.
- **Environment variable** and **startup entry** changes are saved to `.reg` backup files first.
  Removed startup shortcuts are copied to the backup folder.
- **Broken shortcuts** are copied to the backup folder before they are deleted.
- **Services** are exported with `reg export` before they are removed with `sc delete`. A service is
  not removed if its export fails.
- **Store app leftovers** are folders that no installed package uses. They are deleted directly.

Other buttons open another program only when you click them:

- **Backups** opens the backup folder in Windows File Explorer.
- **Show in Explorer**, on an item's right-click menu, shows the item in Windows File Explorer. For shortcuts, **Open shortcut's folder** and **Open target's folder** do the same for the shortcut and for what it points to.
- **Restart as administrator** restarts WinCleaner with administrator rights after a Windows (UAC)
  prompt.
- The **landenlabs.com**, **GitHub** and **privacy policy** links in the **About** dialog open those
  pages in your web browser.

## Information stored on your PC

WinCleaner saves its settings and history in `%LocalAppData%\WinCleaner\state.json`:

- your **Keep temp files newer than** setting,
- the folders you added to check for broken shortcuts, and whether to check subfolders,
- for each cleanup group, how many times and when it was cleaned, how much space was freed, and your
  last checkbox choice,
- the paths of items you cleaned, with how often and when (up to 500 per group),
- the items you unchecked, so they stay unchecked,
- a log of your last 100 cleanups (date, area, number of groups and items, space freed).

Backups are saved in `%LocalAppData%\WinCleaner\backups`. They hold copies of the registry values,
shortcuts and service keys that were changed or removed.

Error reports are saved in `%LocalAppData%\WinCleaner\crashes` (the last 20). They hold the error trace, the
WinCleaner, Windows and .NET versions, and what the app was doing, and can include file paths. After a crash, the
app also reads the Windows event log entries about it. Reports are never sent; they are shared only if you copy
and send one yourself.

This data never leaves your PC unless you share it. To delete it, delete the `%LocalAppData%\WinCleaner` folder. Keep the
backups if you might want to restore a change.

## Children

WinCleaner is a general-purpose utility. It is not directed at children and collects no personal
information from anyone.

## License

WinCleaner is open source under the
[Apache License 2.0](https://github.com/landenlabs/cs-WinCleaner/blob/main/LICENSE). You can read all
of its source code on [GitHub](https://github.com/landenlabs/cs-WinCleaner) and confirm what this
policy describes.

## Changes to this policy

If the app's behavior changes in a way that affects privacy, this page will be updated and the
effective date above will change. The history of this page is public on
[GitHub](https://github.com/landenlabs/cs-WinCleaner/commits/main/docs/privacy.md).

## Contact

For questions about this policy, open an issue at
[github.com/landenlabs/cs-WinCleaner/issues](https://github.com/landenlabs/cs-WinCleaner/issues).
