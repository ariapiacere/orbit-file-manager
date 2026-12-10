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
- `keyscope` holds Ctrl, Shift or Alt by setting the harness thread's key state (no input reaches other programs). Do
  not type while it runs: a real key press can change that state in the middle of a check. Its held-Enter checks (K11)
  send Enter through WPF's input manager inside the harness, so that dialogs' default buttons see it.
- `dialogbusy` replaces the app's batch rename and file operation services (private `MainViewModel` fields, set by
  reflection and restored at the end) with copies that hold a rename or a delete until the check lets it go. Its
  "Recycle Bin" deletes the fixture's own files in `%TEMP%\orbit-dialogbusy`: nothing goes to the real Recycle Bin.

## Modes

Regression (all run by `runall.sh`):

| Mode | What it checks |
|---|---|
| `treeperf` | Folder tree: big folders open at once, retry after a failed expand, click/keyboard/scroll navigation |
| `smallfixes` | 1.3.4 fixes: keys handled before their work awaits (F5, Backspace, Enter), a cut lasts until its move is done (name clash, locked file, another program holding the clipboard as the move ends, text copied meanwhile); a copy finishing while a missing folder opens: the tab stays, is reloaded, keeps the reason once, and a later F5 clears it |
| `reloadkeep` | A reload of the folder on screen (the watcher's, here) keeps an address being typed, the note being typed (text, focus, caret) and the preview with its zoom; Enter on the folder on screen and a tab switch end the address edit, but an address begun while a clicked folder (tree, favorite, Recent) is checked or listed stays when it lands; F5 decodes the preview again; the note box saves to the item it was typed for (another item selected, focus lost, a rename, a queued move of the item, exit), never to the item selected by then; Save Note while the notes file is held says so and writes it once it can; a file moved onto the item in the box (Replace) shows the note that moved in; a preview that failed (a locked text file or image) is tried again by the next reload |
| `search` | Advanced Search: streaming results, cancel, Delete in a folder tab while a search runs, UI thread stalls |
| `renameperf`, `previewperf` | Batch-rename preview and the preview pane stay responsive |
| `copyperf` | Copy speed, a busy UI thread, and what a copy keeps (attributes, dates, download mark, long names) |
| `movewatched`, `movefallback` | Moves of watched folders; moves across volumes |
| `closeprompt` | Closing with copies running asks first |
| `queuebar` | File operation queue bar |
| `clipboard` | Busy clipboard, queue tooltip |
| `newfolder` | New Folder scroll and selection after paste |
| `targetrefresh`, `renamewatched`, `tagfollow` | Only the tabs an operation touched reload; F5 reloads the tabs on screen first and is done when they are (a hidden tab listed before them does not hold them up), and tabs opened, moved or closed during F5 break nothing (a closed one is not loaded or watched again); tags follow renames and moves; a move of the folder on screen does not cancel the open of another folder (if that open fails, the tab shows the folder at its new place with the reason), and an open heading into the moved folder lands at its new place, also when F2 or a batch rename renames a folder no tab shows; a batch rename that shifts numbered folder names along takes a tab inside one to that folder's new name, not on to the next one |
| `targetcapture` | Commands that wait act on the pane and tab they were given: a typed path opens where it was typed though the other pane or another tab was clicked during the check (and a hidden tab's step does not steer the other pane); New Folder, New Text File and Rename select the new item in the tab they were asked in, though the other pane was clicked while the disk worked; Swap swaps the tabs on screen when it was asked; Open Containing Folder from a tab closed during the folder check opens nothing and says so in the status line |
| `thumbjobs` | One thumbnail job per tab: the other pane's reloads, a hidden tab's load and a restored hidden tab do not stop the thumbnails of the tab on screen; hidden tabs make none, and a tab shown again finishes its own; closing a tab stops its thumbnails. The thumbnail slots are held while each disturbance runs, so a warm system thumbnail cache cannot hide a regression |
| `dialogbusy` | A dialog that changes files cannot close while it does: Batch Rename can be cancelled while it checks the names (nothing is renamed, no error), but while it renames it says so, its rules and Cancel are off, Esc and the close box are refused, and when the rename ends the app learns it (tags and the tab inside a renamed folder follow, Undo is offered; a rename that fails shows its error and Cancel then closes). Duplicate Finder: closing during the Recycle Bin check or the delete is refused (no error), Scan Folder, the scan controls, the ticks and Close are off meanwhile, the 'every copy checked' warning is about the ticks at the click, deleted files are never offered again, and the main window refreshes from what was deleted with nothing running behind the closed dialog |
| `renamejump`, `fitcolumns` | No sideways jumps after rename / new folder; fit columns to the pane |
| `drives` | A drive plugged in or removed while Orbit runs |
| `favdock` | Favorites dock pinned at the top of the sidebar |
| `viewswitch`, `tiles`, `listkeys` | View switches (the selection survives a switch without a reload; a click made while an icon-size switch reloads is kept), tile views, Home/End in List view |
| `keyscope` | Which control a key goes to: a button reached with Tab takes Enter, a button left focused by a click does not (Enter opens the list's selection, toolbar Paste does not paste again); Enter in a menu runs the item, and after the menu closes Enter on its button opens it again; in the folder tree Enter opens the row's folder, Delete, Shift+Delete, F2, Ctrl+C and Ctrl+X do nothing and Ctrl+V on a folder the tab does not show, or on the "Loading..." row of a folder being listed, pastes nothing (the latter says to open a folder first); holding Ctrl+V pastes once; Enter held on a button reached with Tab clicks it once (toolbar Paste pastes once) and its repeats do not answer the question Delete asks, nor the name or name clash prompts (a new press does); Enter on a tree row whose folder is still being opened does not open it again (a locked tab gets one new tab, also when another open reaches the tab while the row's path is checked), but once the open has reached a tab and that tab has opened another folder or was closed, it does, even while the earlier open is stuck; in a search tab rooted at a tree row's folder, Ctrl+V on the row pastes nothing and says why, and Enter opens the folder in that tab, clearing the results' quick filter and starting at the top left, also after an open from the results has failed (the tab is no search tab then, but still shows the results); a second Ctrl+Z and Batch Rename are refused while a batch rename undo runs; Ctrl+M runs the Batch Rename command, so a second Ctrl+M while the batch rename still reloads its folder is refused (no dialog on the old names), and Ctrl+Shift+F/U/Z/K run Advanced Search, the Duplicate File Finder, the Folder Size Analyzer and the checksum calculator once (their menu items are off while they run, a second press opens no second window and says why); with two panes, focus moved into the other pane's list, a press on a pane and a keyboard-opened menu decide the pane the keys act on |
| `tabselect` | A tab switch shows the tab's own selection and scroll position (Details, Thumbnails, List sideways, a background tab a copy selected into, a restored tab) and keeps keyboard focus in the list, also after closing the active tab (a focused tile that exists just above the visible part does not take the focus back: that would scroll the list; one on screen does); clicks made while a reload lists the folder are kept; a reload with the same selection leaves the list where it was (not scrolled back to the selection, not moved by the reload itself), also after a Ctrl-click, a selection rectangle or Ctrl+A widened it around the focused item; a search tab whose scope folder opened while it was hidden shows that folder from the top, not at the results' position; after an open from a search tab failed, Open Containing Folder on a result in its scope folder brings the item into view in the folder it opens (the same path was selected in the results), and a reload of that folder with the same selection still leaves the list where it was |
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
