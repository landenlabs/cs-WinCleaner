<img src="icon.png" alt="WinCleaner icon" width="128">

# WinCleaner

### C# Windows Cleanup Tool <!-- VERSION -->v1.0.0 - <!-- DATE -->21-Dec-2026

Visit [landenlabs.com](https://landenlabs.com) for more tools and notes.

## Author / credits
![LanDen Labs](screens/landenlabs.webp)

Author:
  Dennis Lang 2026
  https://landenlabs.com

Copyright © 2026 LanDen Labs - Dennis Lang

## Description

A Windows cleanup tool in C# / WinForms (.NET 10), in the style of Wise Disk Cleaner and CCleaner.
Pick a page in the panel on the left. Each page scans one area and lists **cleanup groups** with checkboxes. Select a group to see its items.

![Temporary Files tab](screens/temporary-files.png)

A purple dot marks pages where some or all items need administrator rights; point at the page to see which.
**Ctrl+Tab** and **Ctrl+Shift+Tab** switch pages.

| Page | What it finds |
| --- | --- |
| **Temporary Files** | User and Windows temp, error reports, crash dumps, blue screen minidumps, live kernel reports, MEMORY.DMP, thumbnail / DirectX / NVIDIA caches, Prefetch, Windows Update and Delivery Optimization caches, old logs, Recycle Bin, Chrome / Edge / Brave / Vivaldi / Firefox caches, Teams / Slack / VS Code caches, npm / NuGet / pip (also of Store Python) / PyInstaller / Yarn / Gradle caches, NuGet packages unused for 90 days, Visual Studio, JetBrains and Android Studio caches |
| **Chrome Deep Clean** | Traces of browsing in every Chrome profile (also Beta, Canary and Chromium): caches, history, cookies, open tabs, site storage, ad and network records, crash reports, temp files, the taskbar jump list and Prefetch entries. Also clears the DNS, ARP and NetBIOS caches, and lists downloads from the last 6 hours (never removed). Bookmarks, passwords, extensions and settings are kept. Close Chrome first |
| **Env Variables** | PATH (and PSModulePath, `*PATH`) entries that are duplicated, blank, missing folders, unreachable drives, or user PATH entries already in the System PATH; variables pointing to missing folders |
| **Store Apps** | Folders in `C:\Program Files\WindowsApps` that no user has installed: old versions left after updates, removed apps, `Deleted` remnants |
| **Startup & Services** | Run / RunOnce entries and Startup-folder shortcuts whose program is gone, leftover Task Manager startup settings, scheduled tasks whose program is gone (never Windows' own), services and on-demand drivers whose file is missing |
| **Registry Leftovers** | Registry entries of programs that were deleted without uninstalling: Installed apps entries, App Paths (Win+R names), "Open with" programs, and firewall rules whose program is gone. Nothing is checked by default. This tidies Windows' lists; it doesn't make programs faster |
| **Shortcuts** | `.lnk` shortcuts on your desktop, the public desktop, and any folders you add in **Settings**, whose target no longer exists. Targets on network, removable or missing drives are not listed |
| **Old IDE Versions** | Data folders that earlier Android Studio and JetBrains IDE versions left in `%LocalAppData%`. The newest version and installed versions are kept. Local History is a separate group. Settings and plugins are not touched |
| **Build Output** | `bin` / `obj`, `node_modules`, Gradle, Maven, Cargo and CMake output, C++ `Debug` / `Release` / `x64`, `.vs` folders, old Visual Studio files (`.ncb`, `.sdf`, `.aps`, upgrade logs), and Python bytecode, tool caches, virtual environments and PyInstaller work folders in the project folders you add in **Settings** |
| **Disk Cleanup** | Status only. The same list and sizes Windows Disk Cleanup (`cleanmgr.exe`) shows, read from the handlers registered under `HKLM\...\Explorer\VolumeCaches`. Run as administrator to get the **Clean up system files** list (Windows Update Cleanup, previous installations, upgrade logs, ...). Nothing is deleted here; **Open Disk Cleanup** starts `cleanmgr` for the selected drive |
| **Python Installs** | List only. Every Python found, with duplicate and unsupported versions marked and how many virtual environments in your project folders use each. Also dead registry entries, user packages with no matching Python, leftovers of failed pip runs, and obsolete packages that break PyInstaller |
| **Taskbar** | List only. Pinned shortcuts and Store apps, open windows, and tray icons of running programs (Windows 11), with name, type, date and path. Click a column header to sort. The date is when a pinned shortcut was created, a Store app was installed or updated, or a running program was started |

Check **Show All** on the Env Variables, Store Apps, Startup & Services and Shortcuts pages to also list every
variable and Path entry, installed package, startup program, scheduled task, service, driver and shortcut. These lists are for information only.

## If something goes wrong

Errors open a dialog with the full trace and a **Copy to clipboard** button. Reports are also saved in
`%LocalAppData%\WinCleaner\crashes` (the last 20). Nothing is sent anywhere.

- Disk Cleanup handlers run in a separate worker process. If one crashes, the report names it, the row is marked
  **Handler crashed** and the other handlers are still checked.
- If WinCleaner itself is ended by a crash that can't be caught, the next start shows what the Windows event log recorded.

## Build and run

```powershell
dotnet build WinCleaner.slnx -c Release
.\src\WinCleaner.App\bin\Release\net10.0-windows10.0.19041.0\WinCleaner.exe
```

The app runs as the normal user. Click **Restart as administrator** for Windows temp files, system
variables, Store leftovers, all-users startup entries, scheduled tasks, services, all-users registry leftovers, firewall rules, and Chrome's Prefetch entries and the ARP and NetBIOS caches.

## How it remembers your cleanups

State is saved to `%LocalAppData%\WinCleaner\state.json`:

- **Groups**: how many times and when each group was cleaned, and your last checkbox choice.
  Groups you have cleaned go to the **Recent cleanups** section at the top. Other groups go to
  **Recommended** (checked) or **Optional** (unchecked). Empty groups and admin-only groups are listed further down.
- **Items**: how often each folder, file or entry was cleaned. Items you clean often are listed first.
- **Exclusions**: if you uncheck an item, it stays unchecked in later scans.
- **Settings**: the extra folders to check for broken shortcuts, whether to check subfolders, and the project folders to check for build output.
- **Theme**: dark or light. Click the half-black, half-white circle in the toolbar to switch.

## Safety

- Temp files newer than the **Keep temp files newer than** setting (default 24 h) are kept. A file's
  age is based on both its creation and write times. A folder's age is based on its creation time.
- Folders that single-file PyInstaller programs run from (`_MEI*` in the temp folders) are kept whole while the program is running.
- **Chrome Deep Clean** checks only caches, temp files and network caches by default. History, cookies, sessions
  and site storage stay unchecked until you choose them. If Chrome is running, you are warned before cleaning.
- A NuGet package version is offered only when none of its files was created or read in the last 90 days and it came
  from a web source. If Windows doesn't record last access times (`fsutil behavior query disablelastaccess`), none are offered.
- **Build Output** offers a folder only when the matching project file is next to it, it holds what that tool generates, and
  git tracks nothing in it. Folders changed within the **Keep temp files newer than** time are kept, and so are folders in a
  repository that git can't read, folders that hold a repository, and `out` folders that CMake didn't make. `dist` folders and
  Python environments are never searched. PyInstaller work folders are known by their contents, so they need no project file.
  C++ folders must hold compiler files and no source files. `Backup` folders, `.user`, `.suo` and `.pdb` files are not listed.
- Junctions and symbolic links are never followed.
- Files that are locked or in use are skipped and reported.
- Changes to environment variables and startup entries are saved to `.reg` backups first. Removed
  startup and broken shortcuts are copied there too. Scheduled tasks are saved as `.xml` files, which Task Scheduler can import. Each service key is exported with `reg export` before
  `sc delete` runs, and a service is not deleted if that export fails. Click **Backups** to open the folder.
- **Registry Leftovers** offers an entry only when its program is missing from a local drive that can be read, and never when it
  is in the Windows folder. An Installed apps entry is kept if its install folder, icon or other programs next to its uninstaller still exist,
  or if it was installed with Windows Installer (msiexec). Each key is exported with `reg export` first and is not deleted if that fails.
  After importing a firewall rule backup, restart Windows to make the rules active again.
- A Store package folder is offered only when Windows' package lists (all users, all package types,
  provisioned packages) and the AppX registry store all leave it out. If those lists can't be read,
  nothing is offered.

## Code layout

```
src/WinCleaner.Core/            class library (no UI)
  Model.cs                      ICleanerModule, CleanupGroup, CleanupEntry, CleanResult
  State/AppState.cs             history, remembered choices, exclusions
  Util/                         FileWalker, PathPattern, PathCheck, RegFile, Shortcut, SystemInfo
  Modules/TempFiles/            TempRuleCatalog (add new locations here), FolderRule, RecycleBinRule, NuGetPackagesRule
  Modules/Chrome/               ChromeDeepCleanModule (Chrome traces, DNS / ARP / NetBIOS caches)
  Modules/EnvironmentVars/      EnvironmentModule
  Modules/StoreApps/            StoreAppsModule
  Modules/Startup/              StartupModule (startup entries, scheduled tasks, services, drivers)
  Modules/RegistryLeftovers/    RegistryLeftoversModule (installed apps, App Paths, "Open with", firewall rules)
  Modules/IdeVersions/          IdeVersionsModule (data of old Android Studio and JetBrains versions)
  Modules/PythonInstalls/       PythonInstallsModule (Python versions and their problems; read-only)
  Modules/BuildOutput/          BuildOutputModule (bin, obj, node_modules, build, target, .vs, __pycache__, .venv in project folders)
  Modules/Shortcuts/            ShortcutsModule (broken .lnk files)
  Modules/Taskbar/              TaskbarScanner (pins, open windows, tray icons; read-only)
  Modules/DiskCleanup/          DiskCleanupScanner (asks cleanmgr's IEmptyVolumeCache handlers for sizes; never purges)
src/WinCleaner.App/             WinForms UI: MainForm (toolbar, pages), NavTree (left navigation), ModulePanel (sectioned group list + item list),
                                DiskCleanupPanel (read-only Disk Cleanup status tab), TaskbarPanel (read-only sortable list),
                                SettingsForm, FolderListEditor, AboutForm, CrashReporter and CrashDialog (error reports),
                                Theme and ThemedListView (dark and light theme),
                                DiskCleanupHost (runs the Disk Cleanup handlers in a worker process)
```

**To add a temp location**, add a `FolderRule` to `TempRuleCatalog.CreateDefault()`.
**To add a new area**, implement `ICleanerModule` and add it to the `modules` array in `MainForm`.

## License

WinCleaner is open source under the [Apache License 2.0](LICENSE).

## Privacy

WinCleaner collects no data and makes no internet connections. See the [privacy policy](docs/privacy.md)
([web version](https://landenlabs.github.io/cs-WinCleaner/privacy.html)).

[Top](#top)
