# Task: add Python cleanup to WinCleaner

Add rules that find Python caches, build output, leftovers and duplicate installs. Work in this repository.
Do the three parts in order. Build after each part and keep each one a separate, reviewable change.
Do not commit or push unless the user asks.

## Read first

- `README.md`: the **Safety** and **Code layout** sections.
- `src/WinCleaner.Core/Model.cs`: `ICleanerModule`, `CleanupGroup`, `CleanupEntry`, `RiskLevel`, `InfoGroup`.
- `src/WinCleaner.Core/Modules/TempFiles/TempRuleCatalog.cs` and `TempRule.cs` (Part 1).
- `src/WinCleaner.Core/Modules/BuildOutput/BuildOutputModule.cs` (Part 2).
- `src/WinCleaner.Core/Modules/IdeVersions/IdeVersionsModule.cs` (the model for Part 3).
- `src/WinCleaner.Core/Modules/EnvironmentVars/EnvironmentModule.cs` and `Modules/Startup/StartupModule.cs`: how registry
  values are backed up before they are changed.
- `src/WinCleaner.Core/Util/`: reuse `FileWalker`, `PathPattern`, `PathCheck`, `GitFiles`, `RegFile` and `RunningApps`.

Match the existing code style, comment style and user-facing wording.

## Safety rules (apply to every part)

1. Never delete a Python install folder. Report it, and let the user run its uninstaller.
2. Never treat `site-packages` or `local-packages` as a cache. They hold installed packages.
3. Different minor versions (3.11 and 3.12) are not duplicates. Both may be needed.
4. Never offer a Python `dist` folder. It may hold the only copy of a release.
5. If something can't be read or decided, keep it and don't offer it.
6. Check every item again just before deleting it, as the existing modules do.
7. Never follow junctions or symbolic links.
8. Nothing new is checked by default (`DefaultChecked = false`).
9. Make no internet connections. `docs/privacy.md` promises this.
10. Don't run any `python.exe` found during a scan. Read files and the registry instead.

---

## Part 1: caches (`TempRuleCatalog.cs`)

**Fix `dev.pip`.** It checks only `%LocalAppData%\pip\cache`. Python from the Microsoft Store keeps its cache inside its
package folder, so the rule misses it. On the developer's PC that is about 1.36 GB. Keep the id `dev.pip`, so saved
choices and history still apply.

```csharp
new FolderRule
{
    Id = "dev.pip", Name = "pip cache", Category = Dev,
    Description = "Downloaded Python packages. They are downloaded or built again when needed.",
    Roots =
    [
        @"%LocalAppData%\pip\cache",
        @"%LocalAppData%\Packages\PythonSoftwareFoundation.Python.*\LocalCache\Local\pip\cache", // Store version
    ],
    Mode = EntryMode.WholeRoot, MinAge = TimeSpan.Zero, Risk = RiskLevel.Low,
},
```

**Add `dev.pyinstaller`** ("PyInstaller cache") with the same settings and these roots:

- `%LocalAppData%\pyinstaller`
- `%LocalAppData%\Packages\PythonSoftwareFoundation.Python.*\LocalCache\Local\pyinstaller`

Don't add folder rules for the uv, Poetry or conda caches. Environments can link to files in them, so they should be
cleaned only with those tools' own commands. That is out of scope here.

---

## Part 2: project output (`BuildOutputModule.cs`)

These use the project folders from Settings. All existing checks still apply: git tracking, minimum age, and no nested repository.

Python project files, called `PythonProjects` below: `pyproject.toml`, `setup.py`, `setup.cfg`, `requirements*.txt`,
`Pipfile`, `tox.ini`, `noxfile.py`.

| Group id | Folder names | Must be next to it | Must be inside it | Risk |
| --- | --- | --- | --- | --- |
| `build.pycache` | `__pycache__` | `*.py` | Only `*.pyc` files (`Strict`) | Low |
| `build.pytools` | `.pytest_cache`, `.mypy_cache`, `.ruff_cache`, `.tox`, `.nox` | `PythonProjects` or `*.py` | Anything | Low |
| `build.venv` | `.venv`, `venv`, `env` | `PythonProjects` | `pyvenv.cfg` | Medium |
| `build.pyinstaller` | See below | See below | `Analysis-*.toc` | Low |

Notes:

- `ScanAsync` gives every group `RiskLevel.Medium`. Add a `Risk` property to `Kind` that defaults to `Medium`, so existing
  kinds don't change.
- `FindKind` runs before `ShouldSearch`, so folders that start with a dot can be matched even though they are never searched.
- **Don't search inside virtual environments.** Skip any folder that holds `pyvenv.cfg`, whatever its name and whether or not
  it was offered. Otherwise the `__pycache__` folders of its packages are listed one by one.
- **`build.venv` description:** say that packages must be installed again, and that packages missing from the requirements
  file are lost.
- **Broken environments:** `pyvenv.cfg` has a line `home = <folder>`. When `PathCheck.IsProvablyMissing` is true for that
  folder, add "Broken: its Python is no longer installed" to the entry's `Detail`. The other checks stay the same.
- **`build.pyinstaller`:** PyInstaller writes `build\<name>\Analysis-00.toc`, one level below `build`, so the `Kind` checks on
  direct contents don't find it. Offer the `<name>` folder itself, not `build`, which may hold other things. Recognize it by
  its own contents: at least one `Analysis-*.toc` and at least one `PYZ-*.toc`, `PKG-*.toc` or `EXE-*.toc`. The folder can have
  any name and the `.spec` file may be elsewhere, so don't require either. It can also be deeper, such as
  `build\onefile\image-viewer`.
- `Clean` calls `FindKind` again and compares the result with the saved kind. Make sure this also works for PyInstaller folders.
- `build` is also a folder name for Gradle and CMake. Those must behave as before.
- Update `GetCleanWarning` to also warn when `python` or `pythonw` is running.

---

## Part 3: new page "Python Installs"

Create `src/WinCleaner.Core/Modules/PythonInstalls/PythonInstallsModule.cs`, with id `pythoninstalls`. Add it to the `modules`
array in `MainForm.cs`, after `IdeVersionsModule`. Give it optional constructor parameters for its roots, like
`IdeVersionsModule`, so it can be tried on a test folder.

### Find the installs

- **Registry (PEP 514):** `Software\Python\<Company>\<Tag>\InstallPath`, default value. Read HKCU, and HKLM in both the 64-bit
  and 32-bit registry views. Skip the company `PyLauncher`; it is reserved and isn't an install. Read `SysVersion` and
  `SysArchitecture` from the `<Tag>` key when they are there. Companies other than `PythonCore` (conda, uv's `Astral`) are
  managed by other tools: list them, but never call them duplicates.
- **Store:** packages named `PythonSoftwareFoundation.Python.*`. See how `StoreAppsModule` lists packages.
- **Unregistered:** `%LocalAppData%\Programs\Python\Python3*`, `%LocalAppData%\Python\pythoncore-*`, `%ProgramFiles%\Python3*`,
  `%ProgramFiles(x86)%\Python3*` and `C:\Python3*`, when they hold `python.exe`.

Merge the same install found in more than one way by comparing `PathCheck.Normalize` paths. A Store install also appears in the
registry, with a path under `WindowsApps`; count it once.

### Groups

| Id | Finds | Action | Risk |
| --- | --- | --- | --- |
| `python.installs` | Duplicate and unsupported installs | Report only | - |
| `python.registry` | Registry entries whose install folder is gone | Back up, then remove | Medium |
| `python.userpackages` | Packages of Python versions that aren't installed | Delete | Medium |
| `python.pipleftovers` | Folders left by a failed pip uninstall or upgrade | Delete | Low |
| `python.backports` | Obsolete packages that break tools | Report only | - |

**`python.installs`**
- A duplicate is the same major.minor version **and** architecture installed more than once.
- Unsupported means past its end-of-life date. Use a small table in the code and check it against
  <https://devguide.python.org/versions/>. As of December 2026, 3.10 and older should be unsupported.
- Show the version, architecture, source, path and reason. Also show how many virtual environments in the project folders use
  the install, from `home` in `pyvenv.cfg`.
- Tell the user to uninstall it in Windows Settings > Installed apps.

**`python.registry`**
- Offer a `<Tag>` key only when `PathCheck.IsProvablyMissing` is true for its `InstallPath`.
- Never offer paths under `WindowsApps`. Windows manages those, and access to them is restricted.
- Export the whole key, with its subkeys, to `context.BackupDirectory` first. If the backup fails, don't remove the key.
- HKLM entries need administrator rights. Put them in their own group with `RequiresAdmin`, and set `AdminNote`.

**`python.userpackages`**
- Look in `%AppData%\Python\Python3*`, where `Python312` means 3.12 and `Python312-32` means 32-bit 3.12.
- Offer a folder only when **no** install of that major.minor version was found, from any company and of any architecture.
- If any source of installs couldn't be read, offer nothing.
- Leave the Store version's `local-packages` alone.

**`python.pipleftovers`**
- pip renames a package folder to start with `~` while it replaces it. A failed run leaves that folder behind.
- Offer folders named `~*` directly inside the `site-packages` of the installs found, `%AppData%\Python\Python3*\site-packages`,
  and the Store version's `LocalCache\local-packages\Python3*\site-packages`.
- Respect the minimum age, and offer nothing while `python`, `pythonw` or `pip` is running.

**`python.backports`**
- Look in the same `site-packages` folders for `pathlib-*.dist-info`, `enum34-*.dist-info` and `typing-*.dist-info`, and the
  same names with `.egg-info`. Match the exact package name, so `typing_extensions` is not reported.
- These are old copies of modules that Python now includes. PyInstaller refuses to run when they are installed.
- Show the command in `Detail`: `python -m pip uninstall pathlib`, using the full path of that install's `python.exe` when known.

**Report-only groups:** `InfoOnly` is described as being for "Show All" lists. Check how `ModulePanel` treats it, and make sure
these two groups are visible without **Show All** and can't be cleaned. Make the smallest UI change that does this.

---

## Check, but don't change

`win.usertemp` cleans `%TEMP%` by file age. Single-file PyInstaller programs unpack to `%TEMP%\_MEI*` and use those files while
they run. If one runs for longer than the minimum age, its unlocked data files might be deleted while it is running. Find out
whether this can happen, and report it to the user with a suggested fix.

## Documentation

- `README.md`: the page table, **Safety** and **Code layout**.
- `docs/privacy.md`: the new places that are read, in the style of the existing list.

## Verify

1. Run `dotnet build WinCleaner.slnx -c Release` with no errors or new warnings. Don't use `build.bat` for this: it closes a
   running WinCleaner and installs the program.
2. Test deletion **only** on a folder tree you create for the purpose. Don't clean the user's real files. Scanning them is fine.
3. In the test tree, confirm that these are **offered**:
   - `__pycache__` with only `.pyc` files, next to a `.py` file
   - `.venv` next to `requirements.txt`, and one with a missing `home` marked as broken
   - a PyInstaller folder at `build\<name>` and one at `build\onefile\<name>`
4. Confirm that these are **not offered**:
   - `__pycache__` with any other file in it
   - `env` without `pyvenv.cfg`
   - `dist`
   - anything tracked by git, or newer than the minimum age
   - `__pycache__` folders inside a virtual environment
5. Confirm that .NET, Node.js, Gradle and CMake results are the same as before.
6. On the developer's PC (Python 3.12 from the Store only), a scan should find the Store pip cache if it hasn't been cleaned,
   and exactly one Python install with no duplicates.

## Report back

List what you changed for each part, what you tested and the results, anything you couldn't test, and what you found about
`_MEI*` folders.
