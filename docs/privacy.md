---
title: Privacy Policy
---

# WinCleaner Privacy Policy

**Effective date:** December 24, 2026
**Publisher:** LanDen Labs

WinCleaner is a free Windows desktop utility that finds and removes temporary files, broken
environment variable entries, leftover Microsoft Store app folders, broken shortcuts, startup
entries, scheduled tasks, services and other registry entries whose program is gone, data of old IDE versions, and build output
in your project folders. It also lists the items on your taskbar. This policy explains what the app reads, what leaves your computer, and what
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
  browser, Teams, Slack, VS Code, Visual Studio, JetBrains, Android Studio, npm, NuGet, pip, PyInstaller, Yarn and Gradle caches): file and folder **names**, **sizes**,
  **attributes** and **dates**.
- **Google Chrome and Chromium data folders**: the names, sizes and dates of the files that hold caches, history,
  cookies, sessions and site data. The history, cookies and site data themselves are **not opened**. WinCleaner reads
  two Chrome settings files, `Local State` and `Preferences`, only for profile names and download folders.
- **NuGet packages**: names, sizes and dates, including when each file was last used. WinCleaner reads your `NuGet.Config`
  for the location of the packages folder, and each unused package's `.nupkg.metadata` file for where it was downloaded from.
- **Android Studio and JetBrains IDE folders**: names, sizes and dates, and two small files, `.home` and
  `product-info.json`, that tell which version is installed.
- **Project folders** you add in **Settings**: names, sizes and dates of files, to find build output. WinCleaner runs your
  installed `git` program (`git ls-files`) to list which files are under version control. It also reads
  `pyvenv.cfg` in Python virtual environments, for the Python they use, and `.sln` files, for whether a solution is C++. It doesn't open your source files.
- **Python installs**: the registry entries under `Software\Python`, the version of each `python.exe` found, and the names,
  sizes and dates of package folders. Python itself is never run. This list is only shown, never saved.
- **Recent downloads**: names, sizes and dates of files added to your download folders in the last 6 hours.
- **Environment variables** (user and system), such as `PATH`, to find duplicate, blank or missing
  entries.
- **Installed Microsoft Store packages**, from Windows' package lists and the AppX registry, and the
  folders in `C:\Program Files\WindowsApps`.
- **Startup entries and services**: the Windows registry `Run` / `RunOnce` keys, Startup-folder
  shortcuts, Task Manager startup settings, and service and driver entries, to check whether the
  program each one points to still exists.
- **Registry entries of installed programs**: the Installed apps list, App Paths, "Open with" programs and Windows Firewall
  rules, to check whether the program each one points to still exists.
- **Scheduled tasks**: the definition of each task you can read, to check whether its program still exists.
- **Running programs**: whether certain programs, such as a browser or an IDE, are running, to warn you before cleaning.
- **Shortcuts** on the desktop and in the folders you add in **Settings**, to check whether each
  target still exists.
- **Taskbar items**: pinned items, the titles of open windows, notification area icons, and the
  program path and start time of the programs they belong to. This list is only shown, never saved.

The app **does not open or read the contents of your documents or other files**. It looks only at
names, sizes, attributes, dates, shortcut targets, task definitions, and the settings and information files named above. What it finds is shown in the app and is **not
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
- **Registry leftovers** you select are saved to `.reg` files before they are deleted. Firewall rules are removed with
  Windows PowerShell's `Remove-NetFirewallRule`.
- **Broken shortcuts** are copied to the backup folder before they are deleted.
- **Scheduled tasks** are saved to `.xml` files before they are deleted. A task is not deleted if that fails.
- **Old IDE data**, **NuGet packages** and **build output** you select are deleted directly, with no backup.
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
- the project folders you added to check for build output,
- your dark or light theme choice, and which pages show all items,
- for each cleanup group, how many times and when it was cleaned, how much space was freed, and your
  last checkbox choice,
- the paths of items you cleaned, with how often and when (up to 500 per group),
- the items you unchecked, so they stay unchecked,
- a log of your last 100 cleanups (date, area, number of groups and items, space freed).

Backups are saved in `%LocalAppData%\WinCleaner\backups`. They hold copies of the registry values,
shortcuts, scheduled tasks and service keys that were changed or removed.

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
