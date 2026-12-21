---
title: Privacy Policy
---

# WinCleaner Privacy Policy

**Effective date:** December 21, 2026
**Publisher:** LanDen Labs

WinCleaner is a free Windows desktop utility that finds and removes temporary files, broken
environment variable entries, leftover Microsoft Store app folders, and startup entries and services
whose program is gone. This policy explains what the app reads, what leaves your computer, and what
is stored.

## Summary

- WinCleaner has **no accounts, no ads, no analytics, no telemetry, no tracking and no crash
  reporting**.
- It is **free**. There are no fees, subscriptions or in-app purchases.
- LanDen Labs **does not collect, receive or store any of your data**. There is no WinCleaner server.
- The app **makes no internet or network connections**. Everything it shows is read on your PC and
  shown only to you.

## Information the app reads on your PC

To find what can be cleaned, WinCleaner reads, locally:

- **Temporary and cache folders** (Windows and user temp, crash dumps, logs, the Recycle Bin, and
  browser, Teams, VS Code, npm, NuGet, pip and Yarn caches): file and folder **names**, **sizes**,
  **attributes** and **dates**.
- **Environment variables** (user and system), such as `PATH`, to find duplicate, blank or missing
  entries.
- **Installed Microsoft Store packages**, from Windows' package lists and the AppX registry, and the
  folders in `C:\Program Files\WindowsApps`.
- **Startup entries and services**: the Windows registry `Run` / `RunOnce` keys, Startup-folder
  shortcuts, Task Manager startup settings, and service and driver entries, to check whether the
  program each one points to still exists.

The app **does not open or read the contents of your documents or other files**. It looks only at
names, sizes, attributes, dates and shortcut targets. What it finds is shown in the app and is **not
sent to LanDen Labs or anyone else**.

## Network activity

WinCleaner doesn't connect to the internet or your local network, and it doesn't check for updates.

## Actions you choose to take

WinCleaner changes your PC only when you click **Clean selected** and confirm:

- **Temporary files** are deleted directly and **do not go to the Recycle Bin**. Emptying the
  Recycle Bin removes its contents for good.
- **Environment variable** and **startup entry** changes are saved to `.reg` backup files first.
  Removed startup shortcuts are copied to the backup folder.
- **Services** are exported with `reg export` before they are removed with `sc delete`. A service is
  not removed if its export fails.
- **Store app leftovers** are folders that no installed package uses. They are deleted directly.

Other buttons open another program only when you click them:

- **Backups** opens the backup folder in Windows File Explorer.
- **Show in Explorer**, on an item's right-click menu, shows the item in Windows File Explorer.
- **Restart as administrator** restarts WinCleaner with administrator rights after a Windows (UAC)
  prompt.
- The **landenlabs.com**, **GitHub** and **privacy policy** links in the **About** dialog open those
  pages in your web browser.

## Information stored on your PC

WinCleaner saves its settings and history in `%LocalAppData%\WinCleaner\state.json`:

- your **Keep temp files newer than** setting,
- for each cleanup group, how many times and when it was cleaned, how much space was freed, and your
  last checkbox choice,
- the paths of items you cleaned, with how often and when (up to 500 per group),
- the items you unchecked, so they stay unchecked,
- a log of your last 100 cleanups (date, area, number of groups and items, space freed).

Backups are saved in `%LocalAppData%\WinCleaner\backups`. They hold copies of the registry values,
shortcuts and service keys that were changed or removed.

This data never leaves your PC. To delete it, delete the `%LocalAppData%\WinCleaner` folder. Keep the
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
