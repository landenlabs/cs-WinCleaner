WinCleaner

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
Each tab scans one area and lists **cleanup groups** with checkboxes. Select a group to see its items.

![Temporary Files tab](screens/temporary-files.png)

| Tab | What it finds |
| --- | --- |
| **Temporary Files** | User and Windows temp, error reports, crash dumps, MEMORY.DMP, thumbnail / DirectX / NVIDIA caches, Prefetch, Windows Update and Delivery Optimization caches, old logs, Recycle Bin, Chrome / Edge / Brave / Vivaldi / Firefox caches, Teams / VS Code caches, npm / NuGet / pip / Yarn caches |
| **Environment Variables** | PATH (and PSModulePath, `*PATH`) entries that are duplicated, blank, missing folders, unreachable drives, or user PATH entries already in the System PATH; variables pointing to missing folders |
| **Store App Leftovers** | Folders in `C:\Program Files\WindowsApps` that no user has installed: old versions left after updates, removed apps, `Deleted` remnants |
| **Startup & Services** | Run / RunOnce entries and Startup-folder shortcuts whose program is gone, leftover Task Manager startup settings, services and on-demand drivers whose file is missing |
| **Disk Cleanup Status** | Status only. The same list and sizes Windows Disk Cleanup (`cleanmgr.exe`) shows, read from the handlers registered under `HKLM\...\Explorer\VolumeCaches`. Run as administrator to get the **Clean up system files** list (Windows Update Cleanup, previous installations, upgrade logs, ...). Nothing is deleted here; **Open Disk Cleanup** starts `cleanmgr` for the selected drive |

## Build and run

```powershell
dotnet build WinCleaner.slnx -c Release
.\src\WinCleaner.App\bin\Release\net10.0-windows10.0.19041.0\WinCleaner.exe
```

The app runs as the normal user. Click **Restart as administrator** for Windows temp files, system
variables, Store leftovers, all-users startup entries and services.

## How it remembers your cleanups

State is saved to `%LocalAppData%\WinCleaner\state.json`:

- **Groups**: how many times and when each group was cleaned, and your last checkbox choice.
  Groups you have cleaned go to the **Recent cleanups** section at the top. Other groups go to
  **Recommended** (checked) or **Optional** (unchecked). Empty groups and admin-only groups are listed further down.
- **Items**: how often each folder, file or entry was cleaned. Items you clean often are listed first.
- **Exclusions**: if you uncheck an item, it stays unchecked in later scans.

## Safety

- Temp files newer than the **Keep temp files newer than** setting (default 24 h) are kept. A file's
  age is based on both its creation and write times. A folder's age is based on its creation time.
- Junctions and symbolic links are never followed.
- Files that are locked or in use are skipped and reported.
- Changes to environment variables and startup entries are saved to `.reg` backups first. Removed
  startup shortcuts are copied there too. Each service key is exported with `reg export` before
  `sc delete` runs, and a service is not deleted if that export fails. Click **Backups** to open the folder.
- A Store package folder is offered only when Windows' package lists (all users, all package types,
  provisioned packages) and the AppX registry store all leave it out. If those lists can't be read,
  nothing is offered.

## Code layout

```
src/WinCleaner.Core/            class library (no UI)
  Model.cs                      ICleanerModule, CleanupGroup, CleanupEntry, CleanResult
  State/AppState.cs             history, remembered choices, exclusions
  Util/                         FileWalker, PathPattern, PathCheck, RegFile, Shortcut, SystemInfo
  Modules/TempFiles/            TempRuleCatalog (add new locations here), FolderRule, RecycleBinRule
  Modules/EnvironmentVars/      EnvironmentModule
  Modules/StoreApps/            StoreAppsModule
  Modules/Startup/              StartupModule (startup entries, services, drivers)
  Modules/DiskCleanup/          DiskCleanupScanner (asks cleanmgr's IEmptyVolumeCache handlers for sizes; never purges)
src/WinCleaner.App/             WinForms UI: MainForm (toolbar, tabs), ModulePanel (sectioned group list + item list),
                                DiskCleanupPanel (read-only Disk Cleanup status tab)
```

**To add a temp location**, add a `FolderRule` to `TempRuleCatalog.CreateDefault()`.
**To add a new area**, implement `ICleanerModule` and add it to the `modules` array in `MainForm`.

## License

WinCleaner is open source under the [Apache License 2.0](LICENSE).

## Privacy

WinCleaner collects no data and makes no network connections. See the [privacy policy](docs/privacy.md)
([web version](https://landenlabs.github.io/cs-WinCleaner/privacy.html)).

[Top](#top)
