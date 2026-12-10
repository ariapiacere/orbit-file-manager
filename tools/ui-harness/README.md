# Orbit UI harness

An in-process UI regression harness. It hosts the real `App` and drives `MainViewModel` and the WPF controls. It checks
the visible state (selection, scrolling, columns, banners, dialogs) and times the UI thread. Each check prints one
`PASS` or `FAIL` line.

It is not part of `OrbitFileManager.sln`, so releases neither build nor run it. Run it before a release that changes
behaviour the unit tests cannot see.

## Requirements

- Windows with an interactive desktop session. The harness opens real windows, uses the clipboard, and in `dropresult`
  moves the real mouse.
- .NET 8 SDK. `dotnet-env.sh` (sourced by `runall.sh`) finds it on `PATH`, in `DOTNET_ROOT` or in
  `%LOCALAPPDATA%\Microsoft\dotnet`, and sets `DOTNET_ROOT` for the harness exe only for that per-user install.
- Git Bash, for `runall.sh`.

## Run

```bash
./runall.sh                       # builds, runs every regression mode, prints out/regress-summary.txt
```

One mode:

```bash
. ./dotnet-env.sh   # finds .NET as runall.sh does (needed for a per-user install)
dotnet build
HARNESS_TIMEOUT_S=400 ./bin/Debug/OrbitHarness.exe <mode> "$(pwd)/out"
```

The exit code is the number of failed checks. Logs, screenshots (`*.png`) and the summary go to `out/` (git-ignored).

## Data and side effects

- Each mode's test folders are created under `%TEMP%` (`orbit_*`, `orbit-*`) and removed at the end of the mode.
  `%TEMP%\orbit-big` is different: a cache of large fixtures (tens of thousands of files, about 150 MB) kept between
  runs so they are not rebuilt each time. Delete it by hand to get the space back; the next run rebuilds it.
- `treeperf` builds `%USERPROFILE%\orbit-tree-test` (about 3,300 folders; the folder tree hides AppData, so it cannot
  be under `%TEMP%`) and removes it on every exit except a harness timeout; the next `treeperf` run reuses or
  rebuilds it.
- The app keeps its settings, sessions and favorites in `bin/Debug/Data`, next to the harness exe,
  not in the user's real Orbit data: the build writes `portable.txt` beside the exe, and the harness refuses to start
  without it. `runall.sh` deletes that session file first so every run starts clean.
- `drives`, `movefallback` and `copyperf` create a temporary drive letter with `subst` (no admin rights needed) and
  remove it afterwards.
- `offline` and `targetrefresh` use `\\192.0.2.1\...`, an address reserved for documentation that never answers.
  Windows remembers an unreachable share for a while and then answers at once. Orbit's own memory of an unreachable
  server is then not exercised, and `offline` logs a `SKIP` line (counted as `skip=` in the summary) instead of a
  pass: run `offline` alone after about two minutes without touching that address to test it. Its stall checks
  measure after one local navigation, so first-run costs of a fresh process are not counted.
- `dropresult` moves the mouse for about two seconds per drop. Do not touch the mouse while it runs.

## Modes

Regression (all run by `runall.sh`):

| Mode | What it checks |
|---|---|
| `treeperf` | Folder tree: big folders open at once, retry after a failed expand, click/keyboard/scroll navigation |
| `smallfixes` | 1.3.4 fixes: keys handled before their work awaits (F5, Backspace, Enter), a cut lasts until its move is done (name clash, locked file, text copied meanwhile); a copy finishing while a missing folder opens: the tab stays, is reloaded, keeps the reason once, and a later F5 clears it |
| `search` | Advanced Search: streaming results, cancel, Delete in a folder tab while a search runs, UI thread stalls |
| `renameperf`, `previewperf` | Batch-rename preview and the preview pane stay responsive |
| `copyperf` | Copy speed, a busy UI thread, and what a copy keeps (attributes, dates, download mark, long names) |
| `movewatched`, `movefallback` | Moves of watched folders; moves across volumes |
| `closeprompt` | Closing with copies running asks first |
| `queuebar` | File operation queue bar |
| `clipboard` | Busy clipboard, queue tooltip |
| `newfolder` | New Folder scroll and selection after paste |
| `targetrefresh`, `renamewatched`, `tagfollow` | Only the tabs an operation touched reload; tags follow renames and moves |
| `renamejump`, `fitcolumns` | No sideways jumps after rename / new folder; fit columns to the pane |
| `drives` | A drive plugged in or removed while Orbit runs |
| `favdock` | Favorites dock pinned at the top of the sidebar |
| `viewswitch`, `tiles`, `listkeys` | View switches, tile views, Home/End in List view |
| `dropresult` | A drop answers its drag source correctly (the source is a harness window that offers copy and move, as another program does): a move never answers Move, a copy answers Copy, Favorites Link |
| `pathsafety` | Names that look like `%VARIABLES%` and other path spellings act on the item shown, never on another one |
| `offline` | Offline network paths do not freeze the window: address bar, second click, settings save, new tab, Favorites drop, copy to an offline pane |

Measurement and one-off modes (not in `runall.sh`):

| Mode | What it does |
|---|---|
| `bigfolder` | Load times for big folders. `BIG_SIZES` (default `1500,5000,15000`), `BIG_VIEWS` (default `Details`), `BIG_GROUP=1` |
| `perfscan` | Everyday actions on big folders, timed |
| `settings` | Data folder location and Clear Temp Files |
| `addprofile` | Times adding items to a 5,000-file folder (profiling helper) |
| `copyrepro` | Reproduces a Ctrl+C problem on real folders. Needs `REPRO_LEFT`, `REPRO_RIGHT` and `REPRO_PICK` (a folder name in `REPRO_LEFT`) |
