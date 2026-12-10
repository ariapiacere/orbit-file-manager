# Engineering Handoff — Orbit File Manager (For Claude)

## 2026-12-11 (after 1.3.5) — 1.3.6: what you see is what you act on

From the review plan: UX1, AS2, UX2, AS3+UX10, AS4+PE2, AS6+PE1, AS7, AS8, AS11, AS1, AS9. 1.3.5 is released
(ec6d8a6); this is 1.3.6. The rule behind them all: a command acts on what the window shows, and a reload never
replaces what the user is doing (selecting, typing an address or a note, looking at a preview).

**The items**
- **UX1. A tab switch shows the tab's own selection and scroll.** Tabs share their pane's ListViews.
  `ListSelectionRules.RowsLeftTheList`: a SelectionChanged that only reports rows no longer in the list is not a user
  deselect, so code that removes rows sets `tab.SelectedItems` itself (`ApplyFilterAndSort`, `RemoveEntries` and
  `InitializeAsSearchTab` do). `OnPaneVmPropertyChanging(ActiveTab)` stores a `LeftTabView` for the tab left (path,
  `ListReplacedCount`, view mode, offsets, focused path, count); `FinishTabSwitch` (Loaded priority) restores it if
  `StillFits`, else top-left (Details always starts at the left), syncs the selection (scrolling to it only when
  nothing was restored) and puts focus back in the list. Queued work for a tab checks it is still `PaneVm.ActiveTab`.
- **AS2. A reload keeps the selection as it is when the listing lands.** `LoadFolderAsync(…, keepSelectionAtLanding)`
  reads `CurrentSelectionPaths()` after the listing, above `IsUnavailable = false; _sessionSelectPath = null` and
  `ApplyFilterAndSort`, with no await in between. Explicit paths (new folder, a copy's files, a rename) win; the
  landing reads `_loadingSelectPaths`. `SyncSelectionIntoActiveList` scrolls only when the selection changed
  (`_lastSynced` = tab, list, primary path, count); a same-selection reload puts back `_offsetBeforeRowsReplaced`
  (replacing rows moves a Details list scrolled to its end).
- **UX2. Keys go to the control that has them, and act on the active pane.** One pure table,
  `KeyRouting.ForListKey(scope, mods, key, isRepeat)`; `Window_PreviewKeyDown` classifies the focus
  (`ClassifyKeyScope`) and runs `RunListKeyAsync`. FileList and Clicked (chrome focused by a click) keep every list
  key; TabbedTo (`_focusedByNavigationKey`) leaves Enter, Delete and F2 to the control. Tree: Enter opens the row
  (`OpenTreeFolderAsync`); Delete, Shift+Delete, F2, Ctrl+C and Ctrl+X do nothing; Ctrl+V pastes only into the folder
  the tab shows. Never activate a pane per key (a press on the other pane must win): besides a click
  (`PaneRoot_PreviewMouseDown`), a pane activates when focus enters its file list from elsewhere in the window
  (`Window_PreviewGotKeyboardFocus`) or its context menu opens (`PaneRoot_ContextMenuOpening`). Repeats are swallowed
  except Backspace, Ctrl+Tab and Alt+arrows.
- **AS8. One batch rename or undo at a time.** `BatchRenameService` runs plans and undos through a `SemaphoreSlim` and
  returns a `BatchRenameResult` with its own `Renamed` pairs (no shared `LastRenamed`). `OpenBatchRenameAsync` refuses
  while an undo runs (`UndoStillRunningMessage`). Commands that must not overlap go through
  `MainWindow.RunOnceAsync(command, stillRunningMessage)`: F2, Ctrl+Z ("Nothing to undo." when there is none) and the
  custom shortcuts BatchRename, AdvancedSearch, DuplicateFinder, FolderSizeAnalyzer and CalculateChecksums; NewTab,
  RestoreClosedTab, ToggleDualPane and ToggleHiddenFiles stay direct. An `AsyncRelayCommand` is not `IsRunning` in its
  synchronous part; modality covers its open dialog.
- **AS3. A reload keeps the address being typed and the preview.** A load ends the address edit only if it opens
  another folder, is not a follow (`keepAddressEdit`) and began while that edit was open (`_addressEditCount`;
  `AddressEditRule(Keep, EditAtStart)` in `_loadingAddressEdit`, passed on as `continuedOpen` by a restart). A command
  that awaits before it opens reads `OpenAddressEdit` before its first await, passes it on and ends only that edit
  (`EndAddressEdit`); never close "whatever edit is open" after an await. A tab switch ends it
  (`BrowserPaneViewModel.OnActiveTabChanged`). `_previewKey` (path, size, mtime) keeps an unchanged file's preview and
  zoom; F5, `RefreshAllTabsAsync`, an operation that touched the file and a `RetryOnReload` preview clear it. Preview
  and note refreshes go through `QueuePreviewRefresh` (one Normal-priority operation), so a reload must leave
  `SelectedItem` final at the end of its continuation.
- **UX10. Notes save themselves, to the item they were typed for.** `ItemNoteEditor` (`MainViewModel.NoteBox`, label
  "Note for <name>") replaces `SelectedItemNote` and belongs to one normalized path: `ShowFor(same)` keeps typed text,
  `ShowFor(other)` first commits to the item left, and `Commit` writes changed text to `NoteBox.ItemPath`, never to
  the selection by then. It saves on a selection change, focus loss (`NoteTextBox_LostKeyboardFocus`), Save Note
  (`NoteBox.Save()`) and exit. Every metadata move goes through `MoveItemMetadata` (`MovePaths`, then
  `NoteBox.FollowMoves`).
- **AS4 + PE2. F5: the tabs on screen first, over copied lists.** `WorkspaceRefresh.Start(shown,
  GetAllOpenTabs().ToList(), …)` awaits only the shown tabs, then "Refreshed workspace."; the others start when those
  are done or after `OthersAfter` (1 s), at most `MaxOthersAtOnce` (3), failures logged under "Refresh". The drive
  rebuild is no longer awaited. `LoadFolderAsync` returns false for a closed tab (`IsClosed`) first thing; keep it
  first. Pass a copied tab list to anything that awaits per tab.
- **AS6 + PE1. One thumbnail job per tab, only on screen.** `TabThumbnailJobs` keeps a CTS per tab and a `_complete`
  set; `ThumbnailsOnScreen` (MainViewModel's `TabThumbnailsLoader`) follows both panes' ActiveTab and Tabs. A hidden
  tab's load starts nothing, hiding or closing stops the job, showing again resumes an unfinished one. A tab's own
  reload, leaving Thumbnails, searching or closing cancels only its own job. Snapshot: shown rows first, then items
  the quick filter hides. Code that changes which tab is shown calls `ThumbnailsOnScreen.Sync()`.
- **AS7. A folder moved while its tab opens another.** A reload after a copy already waits for another open (1.3.5,
  `IsOpeningAnotherFolder`); now a move does too. `FollowRenamedFolders(moves)` offers the moves to every open tab.
  `FollowMovedFoldersAsync` maps `CurrentPath`, `_loadingPath`, `_loadingSelectPaths` and `_historyStepTarget` once
  with `PathValidator.MovedPath(path, moves)` (closest moved folder wins) and decides once: follow (not
  `IsOpeningAnotherFolder`), retarget (the folder on screen is renamed in place, watcher detached,
  `_reloadIfOpenFails` set) or restart (an open heading into the moved tree goes on there with its history flag, items
  to select and address rule). Back then leads to the new name (stack entries are not renamed). Remap with `MovedPath`
  (literal), never GetRelativePath/Combine (SE1).
- **AS11. Commands that await act on the tab and pane they captured.** `OpenPathAsync` (address bar, tree, favorites),
  New Folder, New Text File, Rename, Swap (both tabs at once), Open, Open Containing Folder, Advanced Search and
  Folder Size. `NavigateOrSpawnIfLockedAsync(tab, path)` returns false for a closed tab; it and `OpenInNewTabAsync`
  activate the pane only while it `IsActivePane` ('+' still does). A closed tab: nothing opens, plus "Not opened: …".
  `OnPaneDirectoryNavigated` mirrors and updates the drive summary only for the pane's shown tab. Never read
  ActiveTab/ActivePane again after an await here.
- **AS1. Batch Rename cannot close while it renames.** Apply shows 'Checking…' (`RulesPanel` off; the re-read and the
  plan take a token cancelled in Closed, then a `_closed` check: nothing renamed, no error). `_renaming` is set right
  before `ExecutePlanAsync`, with no await after that check: `CancelBtn` off, 'Renaming…', and Closing refuses Esc,
  Cancel, the close box and Alt+F4. `DialogResult = true` only on an open window; a failure shows its error and stays
  open. ShowDialog returns once the outcome is known, so `OpenBatchRenameAsync` (unchanged) moves tags, follows
  folders and offers Undo; keep released tabs reloading only after it returns.
- **AS9. Duplicate Finder cannot close while it deletes.** `SetDeleting(on, label)` before the first await turns off
  the ticks (`MarksEditable`), `ScanControlsPanel`, `CloseButton` and Recycle ('Checking…', then 'Moving to Recycle
  Bin…' or 'Deleting…'); `Window_Closing` refuses; `UpdateCheckedButtonState` and `RunScanAsync` return early. The
  question, count and 'EVERY copy checked' warning are read at the click; a delete that removed anything clears the
  list before the rescan; `_closed` guards follow each await. `ShowDuplicateFinderDialog` returns the removed paths
  (`FilesModified` is gone); MainViewModel reloads `AffectedTabs.ParentFolders(removed)`.

**Product decisions (intended; do not "fix" them)**
- Per-tab scroll memory; Details starts at the left; a same-selection reload does not scroll; a copy's selection wins.
- Keys act on the active pane; besides a click, a pane activates when keyboard focus enters its file list from
  elsewhere or its context menu opens, never per key. After a mouse click on a control keys still act on the list; a
  control reached with Tab or the arrows keeps Enter, Delete and F2. Tree: Enter opens the folder; Delete,
  Shift+Delete, F2, Ctrl+C and Ctrl+X do nothing. Holding a key runs a file-changing action once; navigation keys
  repeat.
- Notes autosave silently on selection change, focus loss and exit. A tab switch ends the address edit. F5 and Orbit's
  own file operations re-decode the preview; watcher and poll reloads do not. A moved folder is reloaded at its new
  place after a failed open.
- F5 reloads the shown tabs first, the others in the background (at most 3 at once). Hidden tabs stop their thumbnails
  and resume when shown. Commands that await act on their captured tab/pane; a closed tab means nothing opens, plus a
  status message.
- Batch Rename: Cancel allowed during 'Checking…', blocked during 'Renaming…'. Duplicate Finder: close blocked during
  the delete, no Stop button.

**After adversarial review (rounds 1–9: 23 confirmed, all fixed; 4 pre-existing fixed on request; 2 refuted; round 9
confirmed none)**
- **Scroll and focus.** `_lastSynced` is the selection the list shows; the user's own changes write it too
  (`RememberShownSelection`), and code that changes the list's selection under `_isSyncingSelection` must call it, or
  the next same-selection reload scrolls back once. Focus that follows into the list must not scroll (a realized row
  may be off screen): `ListSelectionRules.RowToFocus`.
- **What the list shows counts, not the path.** A search tab's `CurrentPath` is its scope folder. `ShowsSearchResults`
  is true from `InitializeAsSearchTab` until a folder listing lands, even after an open from them failed
  (`IsSearchTab` is false by then). `LoadFolderAsync` uses `replacesTheList = !isSamePath || _showsSearchResults` for
  the quick-filter clear, the landing selection and FolderNavigated; the error, Back and address rules stay on
  `isSamePath`. Raise FolderNavigated only through `RaiseFolderNavigated`: it bumps `ListReplacedCount`, which
  `StillFits` compares. A "does this tab show folder X" check reads `ShowsSearchResults`, not `IsSearchTab`.
- **Tree opens.** Every tree open goes through `MainWindow.OpenFromTree` → `MainViewModel.OpenPathAsync(path,
  pathChecked)`; `_treeOpen` is `(Tab, Path, Task Open, Task PathChecked)`. The tree's own open holds Enter (and a
  click on its row) only while it checks the path (up to 2.5 s); then only the active tab's `IsOpening(path)` decides.
  Keep `pathChecked` before `NavigateOrSpawnIfLockedAsync`. Never test `_treeOpen.Open.IsCompleted` alone (a cancelled
  listing can stay stuck ~20 s in a share call), and add no per-tab open counter (`OpensStarted` was tried and
  removed). Tree Ctrl+V on the 'Loading...' row says "Open a folder first".
- **Held keys.** An auto-repeat of a key a TabbedTo control keeps is swallowed (a button clicks on every Enter
  KeyDown: a held Enter on toolbar Paste pasted ~30 times a second). Every dialog with an IsDefault button hooks
  `PreviewKeyDown += KeyRouting.IgnoreHeldEnter` (ConfirmAction, ConflictResolution, TextPrompt, BatchRename,
  AdvancedSearch, Settings, Update); a new one adds the same line.
- **Note writes.** `Commit` always sets `_stored` (SetNote changes the store's memory even when the file write fails),
  and `_unwritten` records a failed write. `IsDirty` = the text differs, or `WriteStillDue` (`_unwritten`,
  `HasUnsavedChanges`, and the store still holds what the box committed); never `_unwritten` alone, or a replaced
  file's old note is written over the one that moved in. A clean box re-reads the store on `ShowFor(same)` when its
  note changed (a Replace move onto the item). A `SetNote` that changes nothing returns `!_unsaved || SaveLocked()`,
  not true (r4-1: a cleared note whose write failed came back on the next start).
- **Preview retry.** A stand-in preview (read failed, no bitmap, PDF or video without a thumbnail, 'Contents
  inaccessible') sets `FilePreviewData.IsFallback`, and `RetryOnReload` clears the key. PreviewService helpers that
  read the file take `ref bool readFailed`.
- **Folder moves.** Never loop the one-pair follow over a batch: the first pair's load sets `_loadingPath` before its
  await and the next pair moves it again (01→02, 02→03 sent a tab in 01 on to 03). `FollowRenamedFolder(old, new)`
  stays a one-pair wrapper (the harness finds it by name: give no overload that name). `AfterFolderRenames` takes
  `TabsInside` for all pairs first and no longer returns when nothing was released (r2-9). A retarget remaps
  `_loadingSelectPaths` whether or not it restarts the open; a restart passes `continuedOpen: _loadingAddressEdit`.
- **A replaced list is never a same-selection reload** (r8-2). `_lastSynced` is cleared at a tab switch and in
  `OnTabFolderNavigated`, so the selection of another listing is always scrolled into view, even when its path or the
  selected item's path equals what was shown (Open Containing Folder on a result in the scope folder of a search tab
  whose open failed). This relies on the order inside `LoadFolderAsync`: the landing sets the selection (queuing the
  sync at Loaded priority), then raises FolderNavigated, then the sync runs. If that order changes, add
  `ListReplacedCount` to the `_lastSynced` key instead.

**Known gaps**
- Selection: offsets are panel units, so a pane resize or thumbnail-size change while a tab is hidden restores a
  slightly wrong position; grouped lists not verified. A quick-filter change typed during a reload decides what stays
  selected.
- Reloads: after a retarget, `SelectedItem(s)` keep old paths until the other open ends (a session save can write an
  old SelectedPath). A file another program replaces with the same size and mtime keeps its old preview until F5 or a
  selection change. A note typed for an item another program renames is saved under its old path (like tags). Exit
  retries only the box's own text, not other unsaved tags.
- Keys and targets: arrow keys in the inactive pane's list do not update the preview; chrome of the inactive pane
  reached by Tab sends folder keys (Ctrl+V/A/Z, Backspace) to the active pane. Untested: the `IsInThisWindow` guards
  (defensive: WPF does not route menu keys to the window), the repeat rule on built-ins and custom shortcuts, four of
  the `IgnoreHeldEnter` hooks, real OS key repeat, and the captured pane of Open, Advanced Search and Folder Size.
- Dialogs: Batch Rename shows no progress (a dropped share can hold the modal dialog for minutes). When Windows ends
  the session WPF skips Closing, so a rename or delete still running finishes unseen by MainViewModel. Duplicate
  Finder also refuses Close during its Recycle Bin check (up to 2.5 s). Only `dialogbusy` tests the dialogs.

**Pre-existing, not fixed (candidates for 1.3.7)**
- r1-7: Swap says it swapped, but leaves both panes on one folder when one side fails to open.
- r1-11: Ctrl+Z right after a batch rename, while tabs are still following the renamed folders: a tab not yet there
  keeps its watcher (the undo fails) or is left on a vanished path (r2-9 may cover this case; untested).
- r1-12: Duplicate Finder cleanup leaves deleted files listed in open search-result tabs.
- r2-3: a tab that follows its folder's rename or move comes back with nothing selected, scrolled to the top.
- r2-7: a typed, tree, sidebar or favorite open on a slow share lands after a newer open made in the same tab during
  its path check, and replaces it.
- r3-2: a Replace move of a file with no note or tag leaves the replaced file's note and tag on the new file.
- r5-1: an address typed while 'Open nearest folder' checks the parents is closed when the parent opens (Open
  Containing Folder has the same gap).
- r5-4: with synced navigation, the mirror open in the other pane closes an address being typed there.
- r7-3: after a failed open from a search tab, any reload that reaches it (F5, a copy into its folder, Show hidden
  files) replaces the results with the folder; list or toolbar Ctrl+V there pastes into the scope folder.
- r8-1: Open Containing Folder in a search tab whose open has failed replaces the results instead of opening a new tab
  (the command checks `IsSearchTab`, not `ShowsSearchResults`).
- r9-1: in that same state, list Ctrl+V, toolbar Paste, New Folder, New Text File and drops on the results write into
  the scope folder the tab does not show (the tree's Ctrl+V refuses since r7-1). r7-3, r8-1 and r9-1 share one cause:
  after a failed open from search results `IsSearchTab` is false while the list still shows them; one fix (commands
  read `ShowsSearchResults`, or a failed open restores the search state) would close all three.
- r8-3: Up into a parent that does not list the child (a hidden folder with Show hidden files off, or a child deleted
  meanwhile) keeps the old scroll position with nothing selected, instead of starting at the top
  (`hasExplicitSelection` reflects what was asked for, not what was found).
- Also: a reload with nothing selected while Details is scrolled to its end jumps to the last folder row; a queue
  conflict dialog owned by Batch Rename (`GetActiveOwnerWindow`) closes with it: a decision nobody made.

**Harness**
- New modes, all in `runall.sh`: `tabselect` (selection, offsets and focus across tab switches, closes, background
  copies and restored tabs; clicks during a reload; same-selection reloads), `reloadkeep` (address, note and preview
  through a reload; note saves and failed writes; locked-file preview retry), `thumbjobs` (holds ThumbnailService's
  slots so a warm cache hides nothing), `targetcapture` (captured targets), `keyscope` (key scopes, tree keys, held
  Enter, tree opens, commands refused while running, pane activation) and `dialogbusy` (Batch Rename and Duplicate
  Finder while busy, through services swapped by reflection).
- Extended: `targetrefresh` (F5 order, tab list changes, closed tabs), `renamewatched` (AS7, r2-9), `tagfollow` (a
  batch shifting folder names, and its undo), `viewswitch`, `smallfixes` (clipboard held as a cut's move ends).
  `WaitMoveFinished` waits until the job leaves `_cutPastesRunning`, not a fixed 700 ms: a check that reads
  `_activeCutPaths` or the clipboard after a cut-paste waits that way.
- The harness reaches private members by name (`FollowRenamedFolder`, `AfterFolderRenames`, `ReleaseWatchersInside`,
  `ApplyMarqueeSelection`, `MarkTreeSelectionByUser`, `_treeOpen`, `_cutPastesRunning`, `_concurrencyGate`, the two
  services): update it when renaming them. Do not type while `keyscope` runs; it can abort at K2 with
  CLIPBRD_E_CANT_OPEN when another program holds the clipboard (rerun).
- Run order: `keyscope` leaves a dual-pane session with the right pane active, and `viewswitch` (and other modes that
  use `Vm.ActiveTab` with the left pane control) then fails with 0 rows. Delete `bin/Debug/Data/sessions.json` before
  single-mode runs; `runall.sh` clears it only at the start and before `targetrefresh`.
- `targetrefresh`'s 1.3.5 setup check "the offline tab is still waiting for the share" fails when `\\192.0.2.1`
  answers fast on the machine; not a 1.3.6 regression.
- Two real-input checks failed once in a full run and passed every time alone (treeperf 5/5, dropresult 3/3, once
  right after `keyscope`): treeperf "a folder picked earlier does not take the highlight back" (WPF's own recycled-row
  handling, first mode of the run) and dropresult "Orbit's own queue moved both files" (real mouse drag). Rerun the
  mode alone before hunting.

**Tests:** 539 unit tests pass (431 at 1.3.5); `runall.sh`: 31 modes, 508 PASS, 0 FAIL. New:
`ListSelectionRulesTests`, `ItemNoteEditorTests`, `KeyRoutingTests`, `WorkspaceRefreshTests`, `TabThumbnailJobsTests`;
Phase2, Phase3, PathValidator, RenameAndPreviewSpeed, SessionPersistence and TagsAndAffectedTabs tests extended. Each
new test and harness check was checked to fail without its fix, except those the notes call guards. Version bump is
release work: `<Version>` in `Directory.Build.props` only.

## 2026-12-10 (after 1.3.4) — Batch 0 + safety batch 1.3.5: drops, file identity, links, deletes, names

From the review plan: Batch 0 (CH3 harness + CI, X1 drops) and the data-safety items SE1, DA3, GX1, DA6, DA8, CH6.
1.3.4 is released; this is 1.3.5.

**Batch 0**
- **CH3.** The UI harness now lives in `tools/ui-harness/` (`OrbitHarness.csproj`, not in the .sln; `runall.sh` runs
  every mode; `README.md` lists modes and side effects). `.github/workflows/ci.yml` builds the solution and the
  harness with `-warnaserror` and runs the unit tests with `--filter "Category!=Timing"`. Tests with wall-clock
  budgets carry `[Trait("Category", "Timing")]` (FolderTree x2, OfflinePath x2, SearchSession x1, SessionPersistence
  x1, Phase6 x1). `global.json` pins the .NET 8 SDK for every build, CI included. `copyrepro` needs
  `REPRO_LEFT/RIGHT/PICK` env vars (no project paths in the repo). The harness build writes `portable.txt` next to its
  exe (`KeepHarnessDataPortable` target) and `Main` refuses to start without it: the first runs from the repo had no
  marker, so the app used `%LOCALAPPDATA%\OrbitFileManager` (from a shell inside the Claude app, Windows redirects
  that to the Claude package's `LocalCache`, so only test data landed there), `runall.sh` reset the wrong session file
  and `treeperf` read "saved nothing".
- **X1. Drops answered the source wrongly.** WPF leaves `DragEventArgs.Effects` at the source's allowed effects, so
  an unset drop answered Copy|Move|Link. For a move that Orbit performs itself (its queue), a source that sees Move
  deletes its originals ("unoptimized move"). `BrowserPaneControl.AnswerDropSource`: nothing queued → None; copy →
  Copy; move → None (plus `"Performed DropEffect"` = None, which only an in-process source receives). Favorites
  dock → Link. Harness mode
  `dropresult` does real OLE drags (moves the mouse) and checks the answers.

**1.3.5 safety fixes**
- **SE1. Paths are literal.** `NormalizePath` no longer expands `%VARS%`, and a fully qualified path without
  empty/`.`/`..` segments no longer goes through `Path.GetFullPath` (`TryKeepLiteral`), so `nul`, `rep.` and
  `trail ` stay themselves (GetFullPath turned `…\nul` into `\\.\nul` and `rep.` into its neighbour `rep`; deleting
  or moving `rep.` hit `rep`). Typed text only: `ExpandUserInput` (and GetFullPath when the result has `~`, for 8.3
  names in %TEMP%) via `ResolveTypedPath(typed, untouchedValue)` at the address bar, Folder Size, Duplicate Finder
  and Settings. `GetParentDirectoryPath` uses `Path.GetDirectoryName`. `ForFileSystem` / `ToExtendedPath` /
  `NeedsExtendedPath` give the `\\?\` form when Windows would rewrite the path (asked of GetFullPathNameW, see the
  review section below; the first version used a fixed device-name list): permanent
  delete, rename and batch rename work on such names; the Recycle Bin refuses them (the shell cannot take `nul`
  and recycles `rep` for `rep.`), and the queue fails such sources, nested names and destinations with a message
  before changing anything. Full copy/move support would need every source- and destination-side call prefixed at
  once (a half fix sent data to the NUL device in a probe) — deferred.
- **DA3. Same item under another spelling.** `Utilities/FileIdentity` (volume serial + file id, FileIdInfo with
  ByHandle fallback; `Same` compares low 32-bit serial and low 64-bit id when one side fell back; `Chain` walks the
  ancestors of the written and the resolved path). `Services/FileOperations/SamePlace` (per job, queue thread only,
  ids cached): same folder by identity → move Skipped, copy " - Copy"; target name held by the same item (hard link,
  destination junction to the source) → same; destination inside the source → "into itself"; existing target
  folder that is a link into the source → "into itself"; merge into a destination subfolder that links back into
  the source → IOException (source kept when copying; a same-drive merge moves item by item, so what went before
  the stop is already in the destination, and the message says so); before deleting a copied source folder
  `SameItem(source, dest)` → throw.
  Unknown ids (some NAS) keep the text rules and log one warning per job. Probes before the fix lost data with a
  subst alias, `\\localhost\C$`, a destination junction to the source, and a merge through a junction.
- **GX1. Only real links are links.** `Utilities/FileLinks`: a reparse point is a link only when its tag has the
  name-surrogate bit (`FILE_ATTRIBUTE_TAG_INFO`, same rule as .NET's recursive delete); unreadable tag = link.
  Cloud placeholders, dedup files and app aliases are now copied, moved, searched, counted, sized and deleted as
  content (they were skipped, copied as empty folders, or failed to delete). `CountTree`/`MeasureWorkload` use a
  `FileSystemEnumerable` that never recurses through links and swallow enumeration errors (progress only).
  Duplicate Finder skips online-only files (RecallOnDataAccess/Offline) so a scan downloads nothing. 'L' and
  "(Link)" only for links (`FormatAttributes(attrs, isLink)`). `Utilities/NativeFile` holds the shared Win32 calls.
- **DA6. Permanent delete stopped halfway.** `ClearReadOnlyAttributesRecursively` used `new EnumerationOptions()`,
  which skips Hidden|System, so a git repo's read-only objects under hidden `.git` failed after the work files were
  gone. `Services/FileOperations/FileDeleter.DeleteTree/DeleteFile` (from the queue's old private copies, `\\?\`
  paths, link root and nested links removed as links, cancellation per entry) is used by both delete and the queue.
- **DA8. Clear Temp Files only removes Orbit's own files**: update downloads, dated `orbit-yyyyMMdd.jsonl` before
  today, `*.json.tmp` / `.write_probe_*.tmp` in Data older than a minute, old extraction folders. The Cache folder
  (Orbit never writes there) is not touched. Texts updated in Settings and README.
- **CH6. One network rule.** `Utilities/NetworkPaths` (UNC or `DriveType.Network`, cached per letter, only definite
  answers cached; `Reset` on F5 and on drive changes; `Remember` seeded by the drive list). Replaces the copies in
  FolderTreeSource, BrowserTabViewModel and FavoritesService. Delete: `AnyOnNetworkAsync` (now
  `AnyWithoutRecycleBinAsync`, which adds removable drives: see the third review below; time limit, timeout =
  network) makes mapped drives permanent like UNC, with the note "Network locations (shared folders and mapped
  drives) have no Recycle Bin."; `FileOperationService` refuses to recycle a network path (injectable classifier for
  tests); `FileOperationResult.RecycledCount/PermanentlyDeletedCount` and `DeleteSummary` make the status say what
  happened (a removed junction is not "moved to the Recycle Bin"); a cancelled delete says "Delete stopped: N of M".
  Duplicate Finder follows the same rule.

**After an adversarial review of the batch (5 areas, each finding re-checked by a skeptic)**
- **Unknown ids no longer change behaviour for the worse.** `SamePlace` and `FileIdentity.SameItem` fall back to the
  path Windows resolves both sides to (`ResolvedPath`, GetFinalPathNameByHandleW: a mapped drive becomes its
  `\\server\share` path); equal resolved paths = same, different = still unknown (hard links). `MoveByRenaming` only
  leaves the one-step rename on a definite "same place" (`== true`): with `!= false`, a FAT drive root (file id 0)
  turned every folder move there into a file-by-file copy that could stop halfway.
- **Last guards before deleting a source:** a moved top-level file is not deleted when it is the destination file
  (`TransferFileWithProgress`), and a merge stops when an existing real target subfolder is the source itself (merging
  `root\a\x\x` into `Q:\a` = `root\a`, with Q: a subst of root, reached the source as `Q:\a\x\x` and deleted a nested
  file that had only been copied into the source). `IsLinkOrStop` (`FileLinks.TryIsLink`): a folder whose link state
  cannot be read stops its item instead of being recreated as an empty link and then deleted as a real folder.
- **Which names need `\\?\` is asked of Windows** (`NativeFile.FullPathName` = GetFullPathNameW, short names kept):
  Windows 11 rewrites only a bare `nul` and names ending with a dot (any folder) or a space (last name), so `con.h`,
  `aux.c` and a folder `prn` are ordinary again (the fixed list refused to recycle or copy them); Windows 10 still
  rewrites them and Orbit follows. `NormalizePath` collapses a doubled separator (`C:\\x`).
- **A folder Windows would open under another name** (`rep.` opens `rep`) is not opened (`LoadDirectoryAsync`
  answers "Rename it first"), has no children in the tree, and search, Folder Size and Duplicate Finder do not walk
  into it (they listed `rep` twice).
- Search skips a folder whose listing fails halfway (a cloud folder whose sync app is not running) instead of failing
  the whole search, and reads reparse tags only for folders it walks and for matches. Duplicate Finder tests
  online-only before opening anything. `CountTree` creates its enumerable inside the try.
- Delete: `_deleteStarting` is set before the first await (a second Delete during the network check asked twice);
  Duplicate Finder disables its button before the await. A permanent folder delete stopped by an error or Stop
  reports "was only partly deleted (N items inside are gone for good)" (`FileDeleter.DeleteTree` `itemRemoved`,
  `FileOperationResult.PartlyDeletedNames`). `\\?\` is taken out of delete error messages. "No items were deleted"
  instead of "Moved 0 items to the Recycle Bin".
- Logs are named with the invariant (Gregorian) calendar; Clear Temp Files reads old names written with Thai
  settings (`orbit-25691124.jsonl`, Buddhist year) in the current culture. Tab pills got a DragOver handler (the
  cursor judged copy/move by the active tab's folder). "Performed DropEffect" only reaches in-process sources: WPF
  refuses SetData on another program's data object, so the None answer is what protects the source's originals.
- Harness: fixture names neutral (no brand-like names in a public repo); `dropresult` puts the window on screen and
  away from the drag source (after `fitcolumns` left it 1420 px wide its drops landed on other windows), brings it
  to the front before each drag and fails a check naming the window that covers the drop point; `runall.sh` only
  sets DOTNET_ROOT for a per-user .NET (PATH gets the `cygpath -u` form: "C:" split it, so a repo on another drive
  found no dotnet); `.gitattributes` keeps `*.sh` LF.

**After a second review of those fixes (3 areas, skeptic per area; 9 confirmed, all fixed)**
- **Copies of a volume:** a sector clone, a mounted backup image or a shadow copy keeps the serial and file ids of
  the volume it copies, so restoring from one into the live folder was refused as "into itself" (or skipped).
  `FileIdentity.Volume` = the device the handle is on (`GetFinalPathNameByHandleW` VOLUME_NAME_NT|FILE_NAME_OPENED,
  no server round trip), or the `@GMT-…` part of a Previous Versions path on a share; two known, different volumes
  are never the same item. Null for shares (`\\localhost\C$` and C: are one volume under two devices).
- A same-drive merge that stops on a guard, an unreadable link state or an unsupported nested name says "what was
  moved before this point is already in the destination" (`Stopped(movedSome)`), not just "Nothing was deleted".
- Names Windows rewrites: Duplicate Finder reads each candidate by its `\\?\` form (`rep.` was hashed as `rep`, so
  two different files formed a group and one could be deleted); New Folder / New Text File in a tab left on `rep.`
  are refused (they landed in `rep`); Folder Size refuses a `rep.` root and lists a top-level `rep.` unmeasured
  (it measured `rep` twice); the "Rename it first" message names the folder at fault (`PathValidator.RewrittenName`)
  and a typed path with a stray dot that names nothing says "does not exist". `ExpandUserInput` no longer expands
  8.3 names on a share (GetLongPathNameW on the UI thread waited for an offline server).
- Delete status: a folder that Stop left half deleted is reported even when another item failed ("Delete stopped
  with 1 error(s)… 'B' was partly deleted…"); "No items were fully deleted" when only partly deleted folders remain.

**After a third review (3 areas, skeptic per area; 9 confirmed, all fixed)**
- **Snapshot names:** only a segment that starts with the full token (`@GMT-2026.12.01-10.00.00`, what the SMB client
  reads as a snapshot) marks a Previous Versions path. A real folder `@GMT-notes` reached through `\\localhost\C$`
  was taken for a snapshot, so a move from the share into the same folder replaced the file with itself and deleted
  it. Only `\Device\HarddiskVolume…` devices count as volumes (probed: a mapped drive and `\\localhost\C$` both
  report `\Device\Mup`); any other device leaves it to the ids.
- **No Recycle Bin on removable drives:** `NetworkPaths` caches the drive type; `HasNoRecycleBin` = network or
  `DriveType.Removable` (USB flash drives, memory cards), `AnyWithoutRecycleBinAsync` replaces `AnyOnNetworkAsync`
  (its UNC shortcut no longer catches `\\?\C:\`). Delete and Duplicate Finder ask there as for a permanent delete and
  count it as one (Windows deleted for good after its own prompt while Orbit said "Moved to the Recycle Bin");
  `FileOperationService(hasNoRecycleBin:)` refuses a recycle there. `IsNetwork` (watchers, tree) is unchanged.
- Messages name the folder at fault and check the literal folder exists (`PathValidator.CannotOpenReason`): New
  Folder/New Text File, Folder Size (root and the typed-path check) and Duplicate Finder (which no longer scans the
  neighbour of a `rep.` root). Folder Size counts a nested `rep.` as "could not be measured" (was left out silently;
  the text said "restricted"). `NormalizePath` resolves a network path with `~` as text (GetFullPathNameW), so a
  typed `\\server\share\OLD~1\..` no longer asks the server on the UI thread.
- The status note for a folder that Stop left half deleted no longer matches error texts by name (that missed it
  when another item had the same name); see the fourth review for the final rule.
- `runall.sh` finds dotnet on PATH, in DOTNET_ROOT or in `%LOCALAPPDATA%\Microsoft\dotnet`, and points DOTNET_ROOT at
  the dotnet that builds the harness (a per-user .NET needs it; only a folder with `host\fxr` is used).
- Not done (judged low): DFS links (no name-surrogate bit) are walked like folders, as the Windows shell does.
  Listing a large cloud folder opens each reparse file once for its tag. A same-drive merge cannot promise "source
  kept" without a second walk of the tree before the first rename. A snapshot reached through a drive mapped inside
  it has no token in its path and is compared by ids (the safe side: same → skipped).

**After a fourth review (3 areas, skeptic per area; 8 confirmed, all fixed)**
- The snapshot token takes ASCII digits only (`[0-9]`): `\d` also matched Thai and fullwidth digits, and a folder
  named with those is an ordinary folder through the share (same loss as `@GMT-notes`).
- A user's known folder (Desktop, Documents, Pictures, Music, Videos, Downloads, Favorites, Contacts, Links, Saved
  Games, Searches) moved to a share or a removable drive keeps its Recycle Bin, as in Explorer:
  `NetworkPaths.HasNoRecycleBin` excludes paths under them (SHGetKnownFolderPath, re-read on `Reset`).
- Del on a typed `\\?\C:\…` path recycles through the plain path when that names the same item (the shell takes no
  `\\?\`, error 0x7C); otherwise "the Recycle Bin cannot take" it.
- Folder Size checks a rewritten root before the plain existence check: a lone `lonely.` read as "not found".
- The delete status names every folder left partly deleted, by an error or by Stop (`DeleteSummary.PartlyDeletedNote`,
  three names then a count); the error dialog says "...and N more error(s)" past ten.
- `tools/ui-harness/dotnet-env.sh` (sourced by `runall.sh`, and documented for running one mode) finds dotnet on
  PATH, in DOTNET_ROOT or in `%LOCALAPPDATA%\Microsoft\dotnet`, and sets DOTNET_ROOT only for that per-user install
  (pointing it at a machine-wide folder would send the x64 harness to an x86 or arm64 .NET).

**After a fifth review (3 areas, skeptic per area; 5 confirmed, all fixed)**
- Known folders are read with KF_FLAG_DONT_VERIFY: without it Windows checks each folder exists, which waits about
  20 s for an offline server when Documents is redirected to one, on the UI thread on the first delete.
- `AnyWithoutRecycleBinAsync` asks every path, share paths too: a UNC path was answered "no Recycle Bin" before the
  known-folder rule ran (a redirected Documents is a UNC path), and one path per drive was sampled although two
  paths on one drive can now differ.
- The snapshot token is read only after the share or drive root of a network path (`FileIdentity.SnapshotTokenOf`):
  a local folder named with a token before a link to a share made the live share item look like a snapshot, and a
  move then deleted the only copy (needs admin or Developer Mode to create the link; tested as a pure function).
- `\\.\C:\x` and `\\.\UNC\server\share` are the plain paths to Windows, which rewrites them the same way (`rep.`
  opens `rep`): `PathValidator.PlainFormOfDevicePath`, used by NormalizePath, NeedsExtendedPath, ToExtendedPath and
  the network rule. Real devices (`\\.\PhysicalDrive0`) are left alone.
- Harness `offline`: Windows remembers a failed server and then answers "not found" at once; when it does, the
  "not asked again" check only checks the stall (nothing was slow, so Orbit has nothing to remember).

**After a sixth review (3 areas, skeptic per area; 5 confirmed, all fixed)**
- Every other `\\.\` path (`\\.\Volume{…}\x`, `\\.\GLOBALROOT\…`) is rewritten by Windows too: `NeedsExtendedPath`
  asks it like a plain path, and `ToExtendedPath` gives `\\?\` + the rest. Shift+Del of `rep.` through
  `\\.\Volume{…}` deleted `rep`.
- Del refuses a `\\?\` or `\\.\` path the shell cannot take (a volume or device path) with "use Delete Permanently
  (Shift+Del)" instead of the shell's error 0x7C.
- `FileOperationService` takes the shell's recycle step as a parameter (`shellRecycle`); the unit test that recycled
  a real folder on every run now passes a fake, so tests leave nothing in the Recycle Bin.
- Harness `offline`: when Windows answers within Orbit's time limit, the "not asked again" part is logged as `SKIP`
  (and counted as `skip=` in the summary) instead of passing untested.
- Harness README: `%TEMP%\orbit-big` is a fixture cache kept between runs (about 150 MB), not removed per mode.

**After a seventh review (3 areas, skeptic per area; 5 confirmed, all fixed)**
- Copy/move checks the destination name too: from a tab opened as `\\?\C:\…`, `rep.` listed as itself, but the
  plain destination path was rewritten, so the copy was skipped ("rep" was there) or landed on `rep`, and a move then
  deleted the only `rep.`. The queue refuses such an item (top level and inside folders) and deletes nothing.
- A name made only of spaces is kept literally (`TryKeepLiteral`): resolving dropped it, so Del, Shift+Del and
  rename acted on its parent folder (older than this batch; a NAS, WSL or an archive tool can create such names).
- Renaming a folder named `rep.` (as Orbit advises) failed with "Move will not work across volumes": rename and
  batch rename now give both sides the same `\\?\` form.
- Harness: `treeperf` removes `%USERPROFILE%\orbit-tree-test` in a `finally` (it is in the profile because the tree
  hides AppData); README rows for `offline` and `search` now list what they really check.

**After an eighth review (3 areas, skeptic per area; 3 confirmed, all fixed)**
- A copy-then-delete move (to another drive) of a case-sensitive folder (WSL, or `fsutil file setCaseSensitiveInfo`)
  holding `a.txt` and `A.txt` skipped the second (the first's copy answered for it), then deleted the source (older
  than this batch). `TransferTree` now stops on names that differ only by letter case, and on any file that is
  already in a destination folder the job just made (a short 8.3 alias, another program) instead of skipping it.
- Batch rename undo checked the old names through the plain path, so `rep.` beside `rep`, or a name of spaces (its
  parent), read as "now exists in the folder" and the undo was refused for the whole session.
- Harness `treeperf` clears a `retry-away` folder left by a run stopped during its retry step.

**After a ninth review (2 areas, skeptic per area; 2 confirmed, both fixed)**
- The case check stopped every pair of names that differ only by case, also where the destination is
  case-sensitive and keeps both (copies between WSL or `setCaseSensitiveInfo` folders worked before). It now stops
  only when the destination really makes one item of them: the second name already exists there and is the same item
  as the first (`FileIdentity.SameItem`).
- A real folder named like a short name (`LONGFO~1`) was poured into `longfoldername` (whose short name it is in the
  destination), and a move then deleted the source. A name with `~` that is another item's short name in the
  destination stops the item, and without Replace a folder already in the new destination stops it too.
- Found by the harness (`clipboard` failed now and then under load; the bug was older than this batch): a copy into
  folder X that finished while the tab was opening another folder reloaded X (`CurrentPath` is still X during the
  load), which cancelled the other load and brought the tab back. `RefreshAsync` while the tab is loading another
  folder now asks for one reload after that load (`_refreshAfterLoad`): the new folder with any setting changed
  meanwhile (hidden files, F5), or the old folder again if the new one could not open.

**After a tenth review (2 lenses, skeptic per lens; 1 confirmed, fixed)**
- With Replace into a case-sensitive folder, a name differing only by case from an earlier, different item returned
  before the short-name test: a file `longfo~1` followed by a folder `LONGFO~1` merged that folder into an existing
  `longfoldername`. The short-name test now always runs.

**After an eleventh review (2 areas, skeptic per area; 2 confirmed in the tab-reload fix, both fixed)**
- The reload put off while another folder opened ran after a failed open and cleared that open's error banner
  about 0.35 s later. (First fixed by keeping another folder's error through every reload; replaced in the
  thirteenth review, see there.)
- A put-off reload was lost when a newer open replaced the first and failed (each load reset `_refreshAfterLoad`).
  `_reloadIfOpenFails` keeps it until a load of the folder on screen or any successful open.

**After a twelfth review (2 lenses, skeptic per lens; 2 confirmed, both fixed)**
- Keeping another folder's error through reloads also kept it through F5, re-opening the folder from the address bar
  or tree, and Enter: the banner could not be cleared without leaving the folder. (First fixed by clearing it on those
  actions; replaced in the thirteenth review.)
- A watcher change in the folder on screen during another folder's open was dropped (older than this batch), so a
  failed open left a stale list. It now sets `_reloadIfOpenFails` (a reload only if the open fails).

**After a thirteenth review (2 areas, skeptic per area; 3 confirmed, all fixed)**
- The kept banner also stayed after the user fixed its cause in the folder on screen (the rename it asks for, or
  creating the missing folder): those reloads kept it too. Final rule instead of the two earlier ones: only the one
  reload a failed open itself puts off keeps that open's message (`_keepErrorThroughReload`, set in the failure branch
  when that reload is scheduled, consumed by the next load). Every other load clears it as at HEAD (rename, new
  folder, watcher, F5, opening it again), so the F5 special case in `MainViewModel` is gone again.
- Harness README listed Back/Forward and quick filter under `smallfixes`; that mode does not check them (unit tests
  in `HistoryFilterClipboardIconTests` do).
- The harness line below claimed a full pass that the full run after round 12 did not have: `offline` failed its
  address-bar stall check once (440 ms, limit 300) on the first navigation of a fresh process right after the other
  modes (alone: 22-36 ms). `OfflineTest` now navigates to a local folder before its stall checks.

**After a fourteenth review (2 areas, skeptic per area; 1 confirmed, fixed)**
- A same-folder load started inside the 350 ms debounce (a network folder's 5 s poll) used up the keep flag, and the
  scheduled reload then cleared the banner anyway. The load that uses the flag now cancels the scheduled reload (it
  lists the folder after every change seen so far; later changes set `_refreshAfterLoad` as usual).

**After a fifteenth review (2 lenses: the cancel, and a fresh end-to-end look at the reload design; 3 found, 0
confirmed)** - the review loop ends here. Refuted: a debounce already fired and queued on the dispatcher can still
clear the kept message (sub-millisecond window on a 5 s poll, same outcome as HEAD); two notes that the "replaced"
check in `KeepsItsMessageOnce` relies on the 350 ms debounce (as the other `ReloadScheduled` checks do).

**Before the release (audit of everything going public: names and secrets, CI on a GitHub runner, commit contents;
each finding checked by a second reviewer)**
- `fitcolumns` fixture names are now plainly made up (long names are all the test needs).
- `global.json` pins SDK 8.0.425 (`rollForward: latestFeature`) and `ci.yml` installs it from there. Without it the
  runner's newest SDK compiles with C# 14, which binds `array.Reverse()` to the in-place Span overload (void), so
  `SettingsAndNavigationTests` stopped compiling; that line now calls `Enumerable.Reverse` anyway.
- The tab's refresh debounce is an instance field (`_refreshDebounce`, 350 ms); the navigation tests' `NewTab` sets it
  to a minute, so `ReloadScheduled` no longer races the debounce on a slow machine. The `NetworkPaths` local-folder
  checks pass a 30 s timeout (a starved thread pool read as "no Recycle Bin"); the 1500-files load test is Timing.
- The harness builds for `$(OrbitTargetFramework)` without the framework in its output path: the exe is
  `tools/ui-harness/bin/Debug/OrbitHarness.exe` and its data `bin/Debug/Data`, so switching to net10 needs no path
  changes. README runs it from PowerShell through Git Bash.

**Tests:** 431 unit tests (246 before the batch); the snapshot-digit, lone-dotted-root, snapshot-name, short-name,
every-path, link-token, device-path, prefixed-tab move, folder rename, spaces-name, case-clash, case-sensitive copy,
short-name folder, short name after a case variant, tab-reload race, put-off reload, banner kept once,
watcher-during-open and undo tests were checked to fail without their fixes (the case tests return early where
`fsutil` cannot set case sensitivity, the short-name test where the volume has no 8.3 names). **Harness:** last full
run of `runall.sh` (before the release, from the new output path, nothing else running): 25 of 25 modes clean, 298
PASS checks, no SKIP; `pathsafety` new; `smallfixes` checks the put-off reload, its kept banner and a
later F5 (fails without the keep rule).

**Pitfall (Bash tool):** inside a heredoc, `\\` sometimes reaches the program as `\`. Use the Edit tool for any
edit that contains backslashes, and grep the result.

## 2026-12-09 (after 1.3.3) — Five small fixes: Back/Forward history, keys, cut and paste, quick filter, icon cache

Found during the improvement-plan survey. 1.3.3 is released; this is not.

**What was wrong** (all confirmed in code; the harness checks below fail on 1.3.3):
1. **Back/Forward lost history.** `GoBackAsync`/`GoForwardAsync` popped the target and pushed the current folder
   before loading. If the folder could not open (deleted, share offline) the tab stayed where it was, but the entry
   was gone and Forward pointed at the folder on screen. Two quick Back presses also lost a folder: the second
   started from the folder still on screen, so Forward got it twice and the first target vanished.
2. **Keys marked handled too late.** `Window_PreviewKeyDown` set `e.Handled = true` after `await` for F2, Delete,
   Enter, Backspace, F5, Ctrl+N, Ctrl+Shift+N, Shift+Delete, Alt+Left/Right/Up, Ctrl+Z and every custom shortcut.
   Once an async handler yields, the key routes on at once, unhandled, to the focused list or tree. The Folder Size
   dialog's path box had the same bug with Enter.
3. **Cut and paste cleared the clipboard at once.** `PasteAsync` queued the move and then cleared the clipboard
   and the cut marks. If the move failed or was cancelled, the cut was gone.
4. **Quick filter stayed across folders.** A filter typed in one folder applied to the next, which often looked
   empty.
5. **Icon cache emptied itself.** `ShellIntegrationService` kept type icons and per-file icons (.exe/.ico/.lnk) in
   one dictionary and called `Clear()` at 2,048 entries, so a folder of thousands of programs or shortcuts threw
   every icon away again and again.

**Design**
1. `BrowserTabViewModel.StepHistoryAsync` still moves the stacks at once, so repeated Back walks back. While the
   step loads, `_historyBeforeStep` holds the stacks as they were for the folder on screen, and
   `_historyStepTarget` holds the folder the step is heading for. The next step starts from `_historyStepTarget`.
   `SettleHistoryStep` runs when a load finishes, but not when a newer load replaced it. If the step's folder
   opened, the history is kept; otherwise it is restored. That covers a failed load, another folder opened from
   the list, and F5. A session saved meanwhile stores the restored history, and a session restore drops the
   pending step.
2. Every case now sets `e.Handled = true` before its first await. A custom shortcut counts as handled when
   `Enum.IsDefined`, and `ExecuteShortcutActionAsync` returns `Task`.
3. `PasteAsync` keeps the cut and adds the job to `_cutPastesRunning`; pasting the same cut again while it runs
   is refused ("Those items are already being moved"). `ReleaseCutAfterMoveAsync` waits for `job.Finished` and
   reads `FileOperationJob.SourcesNotDone` (failed or not reached; skipped counts as done). It then checks which
   of those still exist (off the UI thread). Only if the clipboard still holds this cut does it act: clear it, or
   put back just the items left. The cut marks follow only if they are still the ones shown at the paste.
   `PathValidator.SamePathSet` compares path lists in any order.
4. `NavigateAsync` clears `QuickFilterText` when the folder changes (not on refresh). `_skipQuickFilterPass`
   stops the clear from filtering the old list once more, and the pending deferred-filter timer is stopped.
5. New `Utilities/LruCache<TKey,TValue>` (lock, dictionary and linked list). Type, folder and drive icons get
   their own cache of 4,096; per-file icons get 2,048 (`ShellIntegrationService(fileIconCacheCapacity)`).
   When full, the entry used least recently goes.

Tests: `HistoryFilterClipboardIconTests` (11):
- Back or Forward to a deleted folder keeps the history, and works once the folder is back.
- Two quick Back presses go back two folders.
- Opening another folder while Back loads keeps the whole history.
- A session saved during a step holds the on-screen history.
- The filter clears on a folder change but not on refresh.
- `SourcesNotDone`, `SamePathSet`, LRU order and concurrency.
- Ten program icons through a cache of 4 leave the type and folder icons cached.

The six tab tests fail against the 1.3.3 `BrowserTabViewModel`. They run on one thread (`UiThreadContext` in the
tests), as the tab does in the app. Under xUnit's own context, awaits resume on several pool threads at once, and
the two-quick-Back test failed once in the first `release.ps1` run. The first press's load finished on another
thread while the second press was still moving the history, leaving Forward as [C, C]. That interleaving cannot
happen on the UI thread. 246 tests pass (5 full Release runs in a row). Harness: new mode `smallfixes`
(17 checks, second in `runall.sh`):
- F5, Backspace and Enter come back handled from the raise itself.
- A move held at a name clash keeps the cut on the clipboard, and a second Ctrl+V is refused.
- After the move, the clipboard is empty and nothing is shown as cut.
- With one file locked, just that file stays cut, and pasting again moves it and empties the clipboard.
- Text copied during a move survives it.

On the 1.3.3 code, 7 of these fail (the three keys and four clipboard checks).

Full regression: all 22 modes before `offline` pass. `offline` failed one check in the full run (address bar
stuck 396 ms; limit 300) and "second click" in back-to-back reruns (the known SMB negative cache). Run alone
after a 2-minute pause, it passes 6/6 (16 ms).

## 2026-12-09 (after 1.3.2) — Folder tree: big folders open at once, rows are virtualized, failed folders retry

Item 8 of the improvement plan. 1.3.2 is released; this is not.

**What was wrong** (confirmed in code and in the harness, 1.3.2):
- `FolderTreeNodeViewModel.LoadChildrenAsync` listed subfolders in the background, then on the UI thread called
  `HasAccessibleSubdirectories` (a directory read) for every child to decide its expand arrow, and added the
  children one `Add` at a time.
- The `TreeView` sat in a `StackPanel` inside the sidebar `ScrollViewer`, so it could not virtualize: every
  subfolder got a `TreeViewItem`. Expanding `C:\Windows\WinSxS` (25,513 folders) froze the window 13–16 s and
  took +1.5 GB.
- `_childrenLoaded` was set before loading and `GetSubdirectoriesAsync` turned any error into "no subfolders": a
  folder expanded while its share was offline (or its drive not ready) lost its arrow until F5 rebuilt the tree.
- Clicking the folder already selected in the tree did nothing (selection does not change, and only
  `SelectedItemChanged` navigated).

**Design**
- `IFolderTreeSource` (`Services/FileSystem/FolderTreeSource.cs`): `ListSubfolders` (`FileBrowserService
  .ListSubfolders`, `FileSystemEnumerable` with `IgnoreInaccessible = false`, so gone/offline/access denied comes
  back as `SubfolderListing.Failed(message)`), `HasSubfolders`, `IsNetworkPath` (UNC or `DriveType.Network`,
  cached per root). `FileSystemFolderTreeSource` reads the hidden/system settings at each call.
- `FolderTreeContext`: source, `IUiDispatcher`, folder icon, error callback, and a token. `MainViewModel` keeps one
  per tree (`FolderTree`), cancels and drops it in `ApplyRebuiltDrives` (F5, hidden-files switch) and `Dispose`.
- Node load: one `Task.Run` lists the folder and builds the child nodes; it checks arrows (`HasSubfolders`) for up
  to `ArrowCheckBudget` (150 ms); folders not reached show an arrow. The UI thread gets one `ReplaceAll` on
  `Children` (now a `BulkObservableCollection`). The remaining checks run on a worker and remove unneeded arrows
  in batches (≤256 or every 100 ms). Network folders skip the checks: every child shows an arrow, an empty one
  loses it when expanded. A failed listing folds the node back up, keeps the "Loading..." row (the arrow) and
  reports "Could not open {path}. {reason}" in the status bar; the next expand lists it again.
- Sidebar: `SidebarRoot` rows are Favorites | lists (Quick Access, Workspaces, Drives, Recent — Recent now sits
  above the tree) | `SidebarTreeSplitter` | `FolderTreeSection`. The tree has its own scrolling with
  `VirtualizingPanel.IsVirtualizing`, `Recycling`, `ScrollUnit=Pixel`; the implicit `TreeViewItem` style now sets
  a `VirtualizingStackPanel` items panel (it replaces the theme style, which normally does). The split is
  `AppSettings.SidebarTreeShare` (0.15–0.85, default 0.5), saved when the splitter is dropped; double-click resets;
  Mini mode collapses tree and splitter (`SyncSidebarLayout` in code-behind). Tree rows use a `DockPanel`, so long
  names end in "...".
- Navigation only on user input: `PreviewMouseLeftButtonDown` (not on the arrow or scrollbar) and arrow/Home/End/
  Page keys mark the next `SelectedItemChanged` as the user's (cleared at Input priority); with recycled rows,
  scrolling a selected folder back into view can re-select it by itself, and that must not open it. Clicking the
  selected folder opens it again if the tab has moved elsewhere.
- Not done (optional in the plan): the tree does not follow the current folder, and F5 still rebuilds (and folds)
  the whole tree.

Measured in the real app (harness `treeperf`, folder expanded at the top of the tree's view):

| | 1.3.2 | Now |
|---|---|---|
| Expand a folder of 3,000 subfolders: shown after | 1.6–1.8 s | 58–117 ms |
| longest UI stall | 1.6–1.8 s | 8–15 ms |
| rows created / memory | 3,000 / +177 MB | 13 / +5 MB |
| Expand `C:\Windows\WinSxS` (25,513): shown after | 13–16 s | 187–247 ms |
| longest UI stall | 13–16 s | 1–6 ms |
| rows created / memory | 25,513 / +1.5 GB | 20 / +17–25 MB |
| Folder unreadable when expanded, back later | arrow lost until F5 | keeps arrow, loads on next expand |
| Click on the already selected folder | nothing | opens it |

Tests: `FolderTreeTests` (6): 3,000 real subfolders arrive in one Reset with every UI step < 50 ms and the right
arrows; 600 slow checks: the list shows before they are done and all arrows settle afterwards; a failed folder
folds back with its arrow, reports the error, and loads on the next expand; network folders are not checked and an
empty one loses its arrow; cancelling the context stops the arrow checks; `ListSubfolders` reports a missing
folder, sorts, and leaves hidden folders out unless asked. 235 pass. Harness: new mode `treeperf` (3,000 folders
in `%USERPROFILE%\orbit-tree-test`, deleted afterwards, plus WinSxS; also click, re-click, Down, holding Down past
the view, Page Down, scrolling without opening, a folder picked earlier not taking the highlight back when scrolled
into view, Mini mode, splitter drag and double-click: 22 checks), first in `runall.sh`. Full regression passes.
`favdock` now counts the lists and the tree together as "the rest of the sidebar". The harness click helper raises
`Mouse.MouseDown` (bubbling) — raising `MouseLeftButtonDown` directly only reaches the element it is raised on.
`runall.sh` now starts from an empty harness session and `previewperf` resets the panes first: a dual-pane session
with the right pane active, left by single-mode runs, made `previewperf` look in the wrong list.
The recycled-row highlight case was checked with WPF's own handling only: the `TreeView` already keeps a folder
picked earlier from taking the highlight back, so no view-model rule was added for it.

## 2026-12-08 (night, after 1.3.1) — Batch rename stays responsive on big selections and never leaves names half-changed; preview decodes once

Item 9 of the improvement plan. 1.3.1 is released; this is not.

**What was wrong** (confirmed in code and in the harness, 1.3.1):
- `BatchRenameDialog` rebuilt the whole plan on the UI thread on every keystroke, and `BuildPlan` asked the disk
  per item: `Directory.Exists` for folder-or-file, `PathValidator.EntryExists` per changed target, plus several
  `NormalizePath` calls (a `~` in a path makes that a disk read too). Typing into Prefix over 5,020 items stalled
  the window up to 295 ms per key on a local disk; on a NAS each of those is a round trip.
- If the second step of a rename failed (temp name → new name), the rollback only moved back items still at a
  temp name: items already renamed kept their new names, and the message said "aborted safely".
- Undo had no rollback at all, and a refused or failed undo had already popped the batch: it could not be retried.
- Preview: every selection change started a load. Holding Down through 200 photos (6000×4000) decoded 77 of them,
  each twice (`BitmapDecoder` with `OnLoad` decodes the full image just to read its size, then `BitmapImage`
  decoded again at 1200 px), peaking at +241 MB.

**Design**
- `RenameSource(FullPath, IsDirectory)`: what to rename, as listed (`MainViewModel.OpenBatchRenameAsync` passes the
  items' own `IsDirectory`). `FolderNames`: the names in each folder of the batch, read once per folder
  (hidden/system included, `AttributesToSkip = 0`), case-insensitive. New `BuildPlan(sources, options,
  existing, ct)` never touches the disk; the old `BuildPlan(paths, options)` remains for tests and builds both.
  Targets compare as plain strings: `ValidateEntryName` already rejects names ending in a space or period.
- `MoveInTwoSteps(pairs, tempPrefix)`, shared by rename and undo: all to temp names, then all to new names. On any
  failure, renamed entries go back to their temp name first (a new name can be another entry's original name),
  then every temp goes back to its original. Returns the error and what could not be restored; the message says
  "Every item has its original name again." or lists the ones that did not.
- Undo: a refused undo (an old name is taken again, or a renamed item is gone) and a failed undo that restored
  everything push the batch back, so Ctrl+Z works once the folder is sorted out.
- `BatchRenameDialog`: changes restart a 150 ms `DispatcherTimer`; the plan is built with `Task.Run` (cancelled by
  the next change) against `FolderNames` read once in the background when the dialog opens. Apply reads the
  folders again and plans the current rules before renaming, so a stale preview or a file that appeared since
  cannot slip through. `IUserDialogService.ShowBatchRenameDialog` now takes `IReadOnlyList<RenameSource>`.
- Preview: `RefreshPreviewAsync` loads at once when the selection was still for ≥250 ms; while it keeps moving it
  waits 120 ms for it to settle (cancelled by the next move). A click is reported twice (the tab's `SelectedItem`
  and `NotifyActiveSelectionChanged` from the list): a request for the item already loading is ignored, otherwise
  the second report would count as movement and delay every click. `PreviewService` decodes one image at a time
  (`SemaphoreSlim`; a decode cannot stop halfway, so abandoned ones would pile up) and reads the size from the
  header (`DelayCreation` + `BitmapCacheOption.None`), then decodes once, straight to 1,200 px wide.

Measured in the real app (harness):

| | 1.3.1 | Now |
|---|---|---|
| Batch rename 5,020 items: longest stall while typing 10 keys at 80 ms | 295 ms | 15 ms |
| first preview after the dialog opens | 183 ms | 82 ms |
| last key → final preview | 94 ms | 172 ms (150 ms wait + build, off the UI thread) |
| Hold Down through 200 JPEGs 6000×4000: previews decoded | 77 | 1–2 (the last; the first press previews at once) |
| peak memory during it | +241 MB | +14–27 MB |
| last key → its preview | 0 ms (already loaded) | 110–123 ms |
| one key press after a pause → its preview | not measured | 61–63 ms |

Tests: `RenameAndPreviewSpeedTests` (5): a 5,001-item plan lists its folder once and needs no disk, a name already
in the folder is a clash, another batch item's name is not; `FolderNames` sees hidden files; a rename whose second
step fails after two items puts all three names back; undo refused keeps the batch, undo failing halfway (file held
open) puts names back and can be retried; a 4800×3200 JPEG previews as a 1200×800 bitmap reporting 4800×3200 and
leaves the file unlocked. 229 pass. Harness: new modes `renameperf` (5,000 files + 20 folders in
`%TEMP%\orbit-big`) and `previewperf` (200 JPEGs), both in `runall.sh`; full regression passes. `runall.sh` now
deletes the harness's own `Data\sessions.json` before `targetrefresh`: tabs restored from earlier runs (16 of them,
some on the offline test share) made its "offline tab is still waiting" setup check fail at random; from an empty
session it passed 3 of 3.

## 2026-12-08 (late night) — Each search tab runs its own search; Delete works during a search; search no longer freezes the window

Item 5 of the improvement plan, plus the search-session slice of item 10. 1.3.0 is released; this is not.

**What was wrong** (all confirmed in code and in the harness, 1.3.0):
- Search set the shared `IsOperationBusy` for its whole run; `ExecuteDeleteAsync` silently returned while it was set,
  so Delete did nothing during a search. The status-bar Cancel stopped search and delete alike.
- Every batch of 50 matches went to the UI thread with a blocking `Dispatcher.Invoke` (Send priority, ahead of
  input), and `AppendSearchResultsBatch` then called `_onItemsLoaded` → `DecorateItems` (a `NormalizePath` per item
  when tags exist), cut marks and a thumbnail restart over **every match so far**: quadratic. A `*` search over
  50,100 files took 9.4–9.8 s with the window stuck for 4.7–9.9 s at a time.
- Closing a search tab only disposed it; the search ran on. Opening a folder in a search tab (double-click a folder
  in the results) left the search appending matches into the folder listing.

**Design** (`ViewModels/SearchSession.cs`, `Utilities/UiDispatcher.cs`).
- `SearchSession`: one search filling one tab, with its own `CancellationTokenSource`. It takes the search as a
  delegate (`Runner`, = `FileSearchService.ExecuteSearchAsync` in the app) and an `IUiDispatcher` (`WpfUiDispatcher`
  at Background priority in the app; `InlineUiDispatcher`, a locked inline runner, in tests), so it is testable
  without WPF. `RunAsync` never throws; it returns `SearchOutcome(End, Found, Error)` with `End` = Completed,
  Stopped (results kept), Abandoned (tab closed or opened a folder) or Failed.
- Worker side (`OnBatch`): `prepareOffUi` tags the new batch (`DecorateItems`, thread-safe), then the batch waits in
  `_pending`. A flush is posted at once if the last one was ≥150 ms ago, else after the rest of the 150 ms.
- UI side (`ShowWaiting`): cut-marks (`prepareOnUi`) and appends at most `MaxRowsPerStep` = 2,000 rows per
  dispatcher operation and posts the rest as a further step, so input runs in between. Rows go in one by one
  (`BrowserTabViewModel.AppendSearchResults`): a single Reset would rebuild the list and drop the focused row,
  and WPF's collection view refuses range adds. Nothing is shown once the tab no longer shows this search.
- End: the rest is shown, then (one UI operation) the outcome is read and the tab let go. Thumbnails and the pane
  comparison run once at the end (`AfterTabItemsChanged`); a search tab in Thumbnails view gets its thumbnails
  when the search ends (before: restarted after every 50 matches).
- `BrowserTabViewModel`: `IsSearching`, `ActiveSearch`, `StopSearchCommand`. `Dispose` and `NavigateAsync` call
  `AbandonSearch` (stop, show nothing more).
- `MainViewModel`: `OpenAdvancedSearchAsync` no longer awaits the search (`RunSearchAsync`, fire and forget), so the
  toolbar button is free at once and several searches can run, one per tab (a new search used to cancel the
  previous one). `_searches` lists the running ones (stopped on Dispose). `IsOperationBusy` is now Delete only;
  Cancel cancels the delete; a second Delete while one runs says so instead of doing nothing silently.
- `FileSearchService`: `MatchBatcher` hands matches over every 50, or sooner once the oldest has waited 150 ms, so
  a search that finds little shows its first matches while it goes on (before: only after 50 matches or the end).
- UI: a spinning arc on the search tab (a button: click to stop; the animation is a `DataTrigger` in the tab
  template targeting the named `RotateTransform` — in a `Path.Style` it threw "Cannot animate … immutable object",
  as template freezables are frozen) and **Stop search** in the status bar for the active tab.

Measured in the real app (harness `search`, 50,100 files in 100 folders, 100 tagged, Details view):

| | 1.3.0 | Now |
|---|---|---|
| `*` search, Search → complete | 9.4–9.8 s | 0.26–0.54 s |
| longest UI stall during it | 4.7–9.9 s | 86 ms warm; 160–220 ms in a fresh process (first new tab's layout; a plain new tab on 1,500 files: 119 ms first, 69 ms after) |
| Delete during a search | does nothing | works (81–86 ms) |
| close a searching tab | search runs on | search ends in 9 ms |
| first of 440 `*.ini` matches over `C:\Windows` | after 50 matches or the end | 0.18 s into a 4–5 s search |

Tests: `SearchSessionTests` (7): 20,000 matches shown once and prepared once each (before ~4 million), in ≤40
flushes; closing the tab cancels at once and nothing more is shown; Stop keeps everything found, including matches
not shown yet; opening a folder in the search tab stops the search and lists only the folder; two search tabs stop
independently; invalid query and thrown error end as Failed; a real `FileSearchService` search through the session.
224 pass. Harness: new mode `search` (tree `%TEMP%\orbit-big\search100x500`, built once; the running-search checks
use `*.ini` over `C:\Windows` because the 50k search now ends too fast to act during it).

Not done: the other item-10 slice, a file-commands coordinator (paste, delete, rename, targeted refresh) behind an
interface with tests; MainViewModel is still not constructible in unit tests. Folder loads still decorate on the
UI thread with `NormalizePath` per item (the `~` cost noted below); search now decorates off the UI thread.

Regression (`runall.sh`, now starting with `search`): search 8, copyperf 25, movewatched 4, movefallback 9,
closeprompt 7, queuebar 9, clipboard 9, newfolder 11, targetrefresh 5, renamewatched 10, tagfollow 12,
renamejump 27, drives 11, fitcolumns 26, favdock 8, viewswitch 11, tiles 23, listkeys 11, offline 6 — all pass
(in this run the 50k search took 244 ms, longest stall 90 ms; offline's view switch 156 ms, limit 300).

## 2026-12-08 (night) — One copy engine; copies keep attributes, dates and the download mark; long names copy

Items 10 (first half) and 7 of the improvement plan. 1.2.13 is released; this is not.

**10. One engine.** `FileOperationService.TransferItemsAsync` and its private copy code (a second engine that only
`MainViewModel.RunFileTransferAsync` used, and that never ran) are gone, with `RunFileTransferAsync` and the
`QueuedTransferHandler` hook. Every copy and move calls `MainViewModel.QueueTransfer` → `FileOperationQueue`.
`FileOperationService` keeps create, rename, delete and the clipboard. Copy/Move to Other Pane are now plain
(synchronous) commands. Tests that ran on both engines run on the queue only (`QueueRunner` test helper).
Not done: the MainViewModel slices the plan also asked for (file-commands coordinator, search session); the
search session belongs with item 5.

**7. What a copy keeps** (`Services/FileOperations/FileCopier.cs`, the one place a file is copied).
- `CopyFileEx` into a part file next to the target (`COPY_FILE_FAIL_IF_EXISTS | ALLOW_DECRYPTED_DESTINATION`).
  It copies every data stream (so `Zone.Identifier`, the downloaded-from-the-internet mark), the attributes
  (ReadOnly, Hidden, System, Archive; not NotContentIndexed) and the modified date. Not the created date.
- In its progress callback, once stream 1 (the content) is complete: `SetFileTime` (created date) and
  `FlushFileBuffers`, on the handle CopyFileEx has open. Re-opening the file to do that cost ~1/3 of the time for
  small files. Fallback if the callback never saw the content complete (not seen): open, set, flush.
- Then `FileTransferCommit.MoveFile` renames it onto the target (a read-only part file renames fine).
- Callback rules: nothing may be thrown back into CopyFileEx. Exceptions (incl. `WaitIfPaused` cancelling) are
  kept, `PROGRESS_CANCEL` is returned, and they are rethrown after. Cancel → `ERROR_REQUEST_ABORTED` (1235) →
  `OperationCanceledException`; CopyFileEx deletes its partial file and `DeletePartFile` makes sure.
- Paths of 240+ characters get `\\?\` / `\\?\UNC\` (`LongPath`): CopyFileEx is not long-path aware.
- Part file: `.{guid:N}.orbit_part` (44 characters whatever the name, so a 230-character name copies; it used to
  be `.{name}.orbit_part_{guid}`, +45 characters, which failed at 211+). **Pitfall: no `~` in it.** .NET's
  `Path.GetFullPath` treats a path containing `~` as a possible 8.3 short name and calls `GetLongPathName`, which
  reads the disk. `PathValidator.NormalizePath` runs on every listed item when tags exist (`DecorateItems`), and
  with a part file `.~…` the UI thread waited up to 0.65 s while a 1 GB copy was being flushed. Same cost today
  for any user file with `~` in its name (Office `~$x.docx`, `name~1`), once per item per folder load, on the UI
  thread, a network round trip on a NAS. Not changed here (plan item 6 suggested looking tags up by `FullPath`).
- Folders: `TransferTree` remembers whether it created the folder; after its contents are in,
  `CopyFolderMetadata` sets attributes (not Archive) and created/modified dates. A folder merged into is left as
  it was. Same-drive moves rename (unchanged), so they kept everything already.
- Not copied: ACLs (as before). Copying to FAT/exFAT drops the streams silently (as `File.Copy` and cmd `copy`
  do; not tested here, no FAT volume without admin).

**Progress no longer waits for the UI thread** (`FileOperationQueue`).
- Every job update was a blocking `Dispatcher.Invoke` (per file), so a busy UI thread slowed the copy 3×.
  `UpdateJob` now posts (`BeginInvoke`). All job updates use one priority, `JobUiPriority = Background`
  (below input and rendering), so they run in order. `WaitForUi()` (an `Invoke` at that priority, ≤5 s) runs
  before `MarkFinished`, so whoever awaits `Finished` sees the final state.
- `LatestProgress`: progress keeps only the newest update; one that arrives after the job paused or stopped is
  dropped (it would overwrite "Paused"). The final update sets `ProcessedFiles`/`CompletedBytes` itself.
- `OutcomeBatch`: item outcomes reach the UI in batches (`FileOperationJob.RecordItems`, one `ItemsToolTip`
  change per batch). One by one, 2,000 items rebuilt the hover text 2,000 times and kept input waiting 0.75 s.

Measured in the real app (harness `copyperf`; 1.2.13 numbers from the same harness built against HEAD):

| | 1.2.13 | now |
|---|---|---|
| 2,000 × 4 KB files | 2.4–7.8 s | 1.9–2.4 s |
| same, UI thread busy 75 % | 7.7–8.7 s | 1.8–2.1 s |
| longest wait for input during it | 37–62 ms | 42–88 ms |
| 1 GB file | 385–1,348 MB/s | 740–1,560 MB/s (disk-bound, varies) |
| longest UI stall during the 1 GB copy | 3–13 ms | 3–4 ms |
| attributes, dates, download mark, 230-char name, folder dates (copy and cross-drive move) | all lost / name fails | all kept |

Standalone (scratch benchmark, 2,000 × 4 KB): old FileStream engine 3.2–4.3 s; CopyFileEx + reopen to flush
3.5 s; CopyFileEx + flush on its own handle 2.1 s. Not measured: NAS-to-same-NAS copy (server-side copy is the
expected gain; needs a share we may write to).

Tests: `CopyKeepsMetadataTests` (10: copy keeps attributes, created/modified dates, Zone.Identifier, hidden folder
dates, hidden+system file, empty file, a 230-character name; the same for a move to another drive letter via
`subst`; merging leaves the existing folder alone; a read-only copy is replaced by the next copy; part-file name;
`LongPath`; every byte reported once; cancel halfway leaves nothing; a callback exception comes back as itself).
Old-engine tests moved to the queue. 217 pass. Harness: new mode `copyperf` (above); part-file checks match
`.orbit_part` anywhere in the name (`PartFiles`); `QueueTransfer` replaces `EnqueueOrRunTransferAsync` /
`QueuedTransferHandler`.

Regression (`runall.sh`, all modes): copyperf 25, movewatched 4, movefallback 9, closeprompt 7, queuebar 9,
clipboard 9, newfolder 11, targetrefresh 5, renamewatched 10, tagfollow 12, renamejump 27, drives 11, fitcolumns 26,
favdock 8, viewswitch 11, tiles 23, listkeys 11 — all pass. `offline` failed once in the full run (view switch with an
offline start folder stuck 349 ms; limit 300) and then passed 6/6 in two reruns after a 2-minute idle gap (43–64 ms).
Back-to-back `offline` runs fail "second click is not asked again" because of the SMB negative cache: always run
`offline` alone, after a pause. Note: that view switch measured 3 ms in the 09:52 run (before 1.2.12/1.2.13) and
43–64 ms now; this batch does not touch view switching or settings; which change moved it is not measured.

## 2026-12-08 (evening) — Only touched tabs reload; tags follow renames and moves; renaming a watched folder works

Items 4 and 6 of the improvement plan, plus the rename bug they exposed. 1.2.12 is released; this is not.

**4. A file operation reloads only the tabs it touched** (`Utilities/AffectedTabs.cs`, `MainViewModel`).
- `RefreshTabsShowingAsync(changedFolders, removedTrees, select)` replaces `RefreshAffectedTabsAsync`, which reloaded
  every open tab one after another (an offline tab listed first held up the destination for its ~21 s timeout).
  Tabs reload in parallel (`Task.WhenAll`); the folder watchers catch everything else.
- `AffectedTabs.ShouldReload`: a tab reloads when it lists a changed folder (destination; for a move also the
  sources' parents), or is at/inside a moved source and not already loading (a tab following a renamed folder is
  loading, so it is not pulled back). Duplicate finder: tabs at/inside the scanned folder. Settings and the hidden
  files toggle still reload every tab (`RefreshAllTabsAsync`, now in parallel).
- Queue jobs: `AfterTransferJobAsync` (UI thread) moves tags, then reloads; the destination selects what was created.

**6. Tags and notes** (`MetadataStoreService`).
- `SetColorTags(paths, hex)` saves item_metadata.json once (tagging 5,000 files used to write it 5,000 times);
  unchanged tags are not written. `SaveCount` is for tests. The store is now locked (safe from any thread).
- `MovePaths(pairs)` carries an item's entry and, for a folder, every entry inside it to the new path. All pairs apply
  at once (a name swap swaps tags); the closest moved ancestor decides; a case-only rename rewrites the key.
- Called after: F2 rename, batch rename and its undo (`BatchRenameService.LastRenamed`, `PeekUndo()`), and queue
  moves (`FileOperationJob.MovedItems`: Done items with their target, incl. "keep both" names). Skipped items keep
  their tag where they are. Not done: copies do not copy tags; deleting does not remove the tag entry (a new file
  with the same name later shows the old tag) — both as before.

**Rename of a folder another tab is inside used to fail** ("access denied": that tab's watcher holds the folder, same
pitfall as the queue move). F2 rename, batch rename and its undo now `ReleaseWatchersInside` the folders first;
afterwards `AfterFolderRenames` sends tabs inside a renamed folder to its new place (`FollowRenamedFolder`, also used
by the queue) and reloads the others, which watches them again. For batch rename the watchers are released before
the (modal) dialog opens.

A folder moved to another drive (copy, then delete) now also calls `FolderRenamed` once its source is gone, so a tab
inside it follows instead of turning "unavailable". Checked: on Windows 11 a folder deletes fine while a watcher is
open inside it (POSIX delete semantics), so no release is needed there.

Also: CS8604 in `OpenContainingFolderAsync` (async probe lost the null-state annotation) fixed.

Tests: `TagsAndAffectedTabsTests` (17: one save for 5,000 tags, rename/move/swap/case-only, folder contents follow,
untagged move writes nothing, batch rename + undo report pairs, which tabs reload) and 2 in `QueuedMoveTests`
(`MovedItems`); 213 pass. UI harness new modes: `targetrefresh` (copy with an offline tab and an unrelated tab open:
destination selects the copy in ~330 ms, the others untouched; a move updates source and destination),
`renamewatched` (taken name refused and the other tab keeps watching; rename with the other pane inside: it follows,
tags kept, watching again) and `tagfollow` (400 tags = 1 save, queue move keeps tags and notes, batch rename dialog
and undo with a tab inside a renamed folder); `movefallback` gained 2 checks (a tab inside a folder moved to another
drive follows it; the source tab updates). All other modes pass. Harness pitfalls: the harness keeps tags in its own
`bin\...\Data\item_metadata.json` (cleared by `ClearTags()`), and right after one run touches `\\192.0.2.1` Windows
answers "not found" at once for a while instead of hanging 21 s, so run `offline` / `targetrefresh` apart.

## 2026-12-08 (later) — Same-drive moves rename, closing asks before cancelling copies, offline paths never freeze

Items 1–3 of the improvement plan (review of 1.2.10).

**1. A move within one drive is a rename** (`FileOperationQueue`).
- `MoveByRenaming` runs first in a move job: every item whose name is free in the destination and whose path has the
  same root is moved with `Directory.Move` / `FileTransferCommit.MoveFile`. Instant, no free space needed, keeps
  attributes, dates, ACLs and links. Only the rest is measured (`MeasureWorkload`) and copied.
- `ERROR_NOT_SAME_DEVICE` (17, e.g. a mounted folder under the same letter) falls back to the copy.
- **Pitfall: a FileSystemWatcher on a folder or any folder inside it makes Windows refuse to rename it** (access
  denied). Every Orbit tab watches its folder, so `MoveDirectoryReleasingHandles` calls
  `FileOperationQueue.ReleaseHandlesUnder` (MainViewModel: `ReleaseWatcher()` on the tabs inside) and retries 3×;
  after the rename `FolderRenamed` sends those tabs to the folder's new place. Harness mode `movewatched` covers it.
- A locked folder (a file in it open without delete sharing) fails with "could not be moved, nothing was changed… may
  be open in another program". It is deliberately *not* copied: copy-then-delete would leave two copies.
- Moving into an existing folder on the same drive (conflict → Overwrite) moves file by file and renames whole
  subfolders that are new to the destination (`TransferTree` with `renameItems`). Then `DeleteEmptiedTree` removes
  the emptied source; anything left (skipped) is reported, never deleted.
- Cross-drive moves still copy everything first and delete the source only at the end (cancel = source intact).
  `DeleteTreeEvenIfReadOnly` / `DeleteFileEvenIfReadOnly` clear read-only first (a `.git\objects` file used to fail
  the move after the whole copy). Links inside are recreated as symbolic links when Windows allows it
  (`RecreateFolderLink`, needs Developer Mode / admin), else an empty folder as before; never followed.
- Summary for renamed items: "Completed (N items moved)".
- Pitfall: `Directory.Delete(recursive: true)` on a tree containing a junction can remove the junction and still
  throw "access denied" (seen in tests). Product code removes links with `Delete(recursive: false)`.

**2. Closing or updating asks before it cancels copies** (`MainWindow.Window_Closing`, `MainViewModel`).
- `ConfirmStopRunningWork(forUpdate)` → "Close Orbit" / "Update Orbit" dialog with [Keep Orbit Open] and
  [Cancel and Close] / [Cancel and Update] (`ConfirmAction` got an optional `cancelButtonLabel`). It also covers a
  running delete (`_deleteRunning`). Asked once: the close that follows an accepted update does not ask again.
- `InstallUpdate` asks *before* the update dialog (once the installer runs, Orbit has to close).
- On close with copies running: the close is cancelled, the window is disabled, `FileOperationQueue.CancelAllAsync`
  cancels every job and waits ≤ 3 s (`FileOperationJob.Finished`) so the running copy deletes its part file, then the
  window closes for real.
- Not done: marking part files Hidden, and cleaning stale `.orbit_part_` files left by a crash.

**3. Offline network paths never freeze the window** (`Utilities/PathProbe.cs`).
- `PathProbe.GetKindAsync` / `DirectoryExistsAsync`: the check runs on a worker thread with a 2.5 s limit. A drive or
  server (`LocationKey`: `\\server` or `X:`) that does not answer is "unreachable" for 20 s and is not asked again;
  F5 (`RefreshAsync`) calls `PathProbe.Reset()`.
- Used by: address bar / favorites / tree clicks (`NavigateToPathAsync` file check), `NewTabAsync` (a named folder now
  opens as is), sync navigation (`MirrorNavigateAsync`), search defaults, Open Containing Folder, Favorites drop,
  checksum tool (now `OpenChecksumToolAsync`), duplicate finder / folder size (`ResolveTargetFolderForToolAsync`).
- No disk check at all: settings save (`Sanitize` only fills a blank start folder; an offline start folder is kept and
  opens as an unavailable tab), Copy/Move to other pane (uses `IsUnavailable`; the queue checks the destination),
  Favorites DragOver (format only), drop on a tab, Add to Favorites (the folder was just listed).
- Quick Access uses `SpecialFolderOption.DoNotVerify` and checks only local folders (redirected Documents on a server).
- A network folder's watcher is created on a worker thread (`StartNetworkWatcherAsync`); it is polled meanwhile.
- Measured with `\\192.0.2.1` (the plain check takes 21 s): longest UI stall 1–43 ms for address bar, second click,
  view switch with that start folder, new tab, Favorites drop and copy to an offline pane.
- Not covered: the checks inside the tool dialogs (Advanced Search, Checksums, Duplicates, Folder Size, Settings) on a
  path picked in the dialog.

Tests: `QueuedMoveTests` (7: rename keeps attributes/dates, merge file by file, junction kept, watched folder, open file → nothing
changed, only the taken name asks, `CancelAllAsync` removes the part file) and `OfflinePathTests` (8); 195 pass.
UI harness (scratchpad) new modes: `offline` (6 checks), `movewatched` (4), `movefallback` (cross-root move via `subst`: read-only
sources removed, cancel leaves the source whole) and `closeprompt` (Keep Orbit Open / update prompt / Cancel and
Close removes the part file). All other modes pass except `copyrepro`, a one-off repro whose `R:\` project folder no
longer exists.

## 2026-12-08 — 1.2.11 hotfix: review findings on the 1.2.10 tile views

A review of 1.2.10 found five problems in the new code and one older one. All are fixed:

1. **List view Home/End landed on the wrong item.** In a sideways (column-first) panel, ListBox's own Home/End
   logic picks a tile in the current column. `VirtualizingWrapPanel` now handles Home/End itself
   (`OnOwnerPreviewKeyDown` → `GoToEdge`) in every tile view: plain = select that item only, Shift = extend from
   the anchor, Ctrl = move the focus only. Selection uses ListBox's protected `SetSelectedItems` (via reflection).
   Pitfall: `ListBox.AnchorItem` *returns* an internal `ItemsControl.ItemInfo` wrapper but its *setter* takes the
   plain item and throws unless that item's tile exists — see `GetAnchorItem` / `SetAnchorItem`.
2. **The drive watcher could drop an F5 / startup / hidden-files rebuild.** `RefreshDrivesAndTreeAsync` and
   `RefreshDrivesInPlaceAsync` shared one version counter, so an in-place refresh overtook the rebuild. Now a
   rebuild has its own counter; an in-place refresh that arrives while a rebuild is reading sets
   `_drivesChangedDuringRebuild` and runs after the rebuild finishes.
3. **Thumbnails kept loading after leaving Thumbnails view** (until the folder was read again). `MainViewModel`
   now cancels on the `ViewMode` change itself (`OnActiveTabPropertyChanged`).
4. **The wheel step ignored the wheel delta** (a touchpad's small deltas each scrolled a whole row/column). The
   panel reads `|Delta| / 120` from the list's `PreviewMouseWheel` and scales the next step by it and by the
   Windows "lines per notch" setting (relative to the default 3; "one screen" counts as 3).
5. **`OnItemsChanged` Move removed the wrong tile** — it used `Position` (the new place) instead of
   `OldPosition`. `TileViewTests.MovingItemsKeepsEveryTileInItsPlace` fails on the old line.
6. **(Older) List view Up / Back could leave the selected folder off screen.** `ResetScrollToLeftAndTop` reset the
   horizontal offset after the list had scrolled to the folder; in List view the horizontal axis is the folder's
   scroll position, so it is now reset only together with the vertical one.

Tests: `TileViewTests` +3 (`TheWheelStepFollowsTheWheelDelta`, `HomeAndEndSelectLikeTheListWould`,
`MovingItemsKeepsEveryTileInItsPlace`); 180 unit tests pass. UI harness: new `listkeys` mode (11 checks: Home/End,
Shift+Home over 5,020 items, Ctrl+End, wheel quarter/full notch, Up keeps `sub_0900` in view, thumbnails stop,
drive rebuild survives a watcher refresh) plus `tiles`, `viewswitch`, `drives`, `newfolder`, `renamejump`,
`fitcolumns` — all pass. Harness `PressKey` now skips KeyDown when PreviewKeyDown was handled (as real input does);
the old behaviour had hidden bug 1.

## 2026-12-07 — Performance pass: virtual tile views, faster thumbnails, drives off the UI thread

Measured with the UI harness `perfscan` mode on the dev PC (worst UI stall in brackets):

| Action | Before | After |
|---|---|---|
| Switch a 5,000-file folder to List | 9.0 s (5.5 s) | 0.05 s (0.03 s) |
| ... to Small icons (5,000 selected) | 18.7 s (9.5 s) | 0.05 s (0.03 s) |
| ... to Large icons | 19.9 s (10 s) | 0.09 s (0.03 s) |
| Quick filter, 15,000 files | 347 ms per keystroke | 122 ms once typing pauses |
| 400 new photos in Thumbnails | 6.4 s | 1.4 s |
| Copy 2,000 small files | 7.1 s (0.8 s) | 5.0 s (0.03 s) |

- **Tile views are virtual:** `Controls/VirtualizingWrapPanel` (a `VirtualizingPanel` + `IScrollInfo`) replaces
  the `WrapPanel` of List, Small icons, Large icons and Thumbnails. Only on-screen tiles (plus one line before and
  after) exist: 35 of 5,020 in Large icons.
  - Every tile of a view has one slot size (`ItemWidth` × `ItemHeight`, margins included); a missing one is
    measured from the first tile (the List view's height). Position = f(index).
  - `Orientation` Horizontal fills rows and scrolls down; Vertical (List) fills columns, scrolls sideways, and the
    wheel scrolls one column sideways (it did nothing before).
  - `BringIndexIntoView` sets the offset and runs `UpdateLayout`, so ScrollIntoView, End/Home, arrows, Page Down
    and type-to-select reach tiles that do not exist yet. The focused tile is never removed while off screen.
  - The four ListViews set `ScrollViewer.CanContentScroll="True"` so the panel does the scrolling.
  - `MarqueeSelector` takes tile bounds from `VirtualizingWrapPanel.ItemBounds(i)` in whole-layout coordinates
    (panel + `ScrollOffset`), so the rubber band works across a scroll and over tiles that are not created.
- **View switch no longer re-reads the folder** unless the icon size changes (`BrowserTabViewModel.UsesLargeIcons`:
  Details / List / Small use 16 px, Large / Thumbnails 32 px). It used to reload and build the new view twice.
- **Selection pushed into a list in one step:** `BrowserPaneControl.ReplaceListSelection` uses `SelectAll` or
  `ListBox.SetSelectedItems` (protected, called by reflection) instead of 5,000 `SelectedItems.Add` calls (1.8 s).
- **Thumbnails:** `ThumbnailService.PopulateThumbnailsForTabAsync` makes 4 at a time (`Parallel.ForEachAsync`;
  the old loop awaited each one, so the 4-slot gate never had more than one) and hands them to the UI at
  Background priority. `MainViewModel.TriggerThumbnailLoadForTab` cancels the load when its tab leaves Thumbnails.
- **Quick filter:** from `DeferQuickFilterFromItems` (3,000) items it runs 150 ms after typing pauses; clearing
  it and smaller folders still run at once (tests rely on that).
- **Drives off the UI thread:** `RefreshDrivesAndTree` is now `RefreshDrivesAndTreeAsync` (startup, F5, the
  hidden/system-files switches). It reads the drives in `Task.Run` and shares `_driveRefreshVersion` with
  `RefreshDrivesInPlaceAsync`, so the newest refresh wins. F5 refreshes the open folders while the drives load.
- **Unexpected-error box:** `App.UnexpectedErrorText` always names the exception type (unwrapping
  TargetInvocation/Aggregate), says "(no further details)" for an empty message and shows the log folder. Only one
  box at a time (`_showingErrorDialog`); repeats go to the log. Unobserved task exceptions and AppDomain crashes
  are now logged too.
- **Left as is:**
  - Copying many small files is held back by `Flush(flushToDisk: true)` per file in `TransferSingleFile`: a
    deliberate durability choice from 1.1.0, not changed.
  - Quick filter / Back on 15,000 files still stalls ~120 ms (one Details Reset).
  - The End/Home 2 px nudge and the rare one-frame flicker (see 2026-11-19) are unchanged.
- **Tests:** `TileViewTests` (5): only on-screen tiles exist and `ItemBounds` matches real tiles, ScrollIntoView of
  a tile that does not exist, List orientation + wheel, view switch without reload, error text. 177 tests pass.
- **UI harness:**
  - `tiles` mode (23 checks): tile count, scroll height, selecting item 4,000 from the view model, End / Home /
    Down / Right / 12× Down past the edge / Page Down, wheel step, rubber band 3×2 then 3×5 after scrolling during
    the drag, narrower window, Small / List / Thumbnails, List scrolls and the wheel moves a column.
  - `perfscan` mode: the table above. Delete `%TEMP%\orbit-big\img400` first for a cold thumbnail number (the
    images are reused and Windows caches their thumbnails).
  - `viewswitch` 11, `drives` 11, `newfolder` 11, `renamejump` 27, `fitcolumns` 26, `favdock` 8, `clipboard` 9,
    `settings` 8, `queuebar` 9 still pass. `copyrepro` needs a folder on S:\ that no longer exists.

## 2026-11-26 — Big folders open without freezing

A folder of 1,000+ files froze the window while it loaded. On the dev PC, before → after:

| Details view | Before | After |
|---|---|---|
| 1,500 files | 4.1 s | 0.07 s |
| 5,000 files | 8.9–10 s | 0.05 s |
| 15,000 files | 65–87 s | about 0.1 s |

The times are open / F5 / sort, longest UI stall. Sort froze as long as open, so the cost was on the UI thread,
not in reading the folder.
- **Cause 1, all five views were bound:** each pane has five `ListView`s (Details, List, Small, Large,
  Thumbnails), and all were bound to `DisplayedItems`, including the four Collapsed ones. Refilling 5,000 rows
  took:
  - 3.5 s with all five bound;
  - about 0.45 s for each hidden WrapPanel view bound alone;
  - 62 ms with Details alone;
  - 4 ms with none.
  - **Fix:** `ItemsSource` is now a `MultiBinding` (`DisplayedItems`, `ViewMode`) through
    `ItemsForViewModeConverter`, so only the showing view gets the rows and the hidden ones get null.
    `FileListView_SelectionChanged` already ignores a list that is not Visible, so switching view keeps the
    selection.
- **Cause 2, one notice per row:** `ApplyFilterAndSort` cleared and then added rows one at a time.
  `DisplayedItems` is now a `BulkObservableCollection` and `ReplaceAll` raises a single Reset. Search results
  still append per batch with `Add`.
- **Cause 3, grouping turned off virtualization:** Group by type disabled row virtualization (1,500 files 1.4 s,
  5,000 files 4 s). `DetailsListView` now has `VirtualizingPanel.IsVirtualizingWhenGrouping="True"`, so grouped
  loads also take about 0.1 s for 15,000 files.
- **Still slow-ish (fixed 2026-12-07, `VirtualizingWrapPanel`):** List / Small icons / Large icons / Thumbnails
  used a plain `WrapPanel`, which creates every tile. Large icons took 0.5 s for 1,500 files, 1 s for 5,000 and
  3 s for 15,000.
- **Tests:** `BigFolderListTests` (6). 172 tests pass.
- **UI harness:**
  - `bigfolder` mode times open, F5 and sort for 1,500 / 5,000 / 15,000 files. `BIG_VIEWS`, `BIG_SIZES` and
    `BIG_GROUP=1` choose the view, the folder sizes and grouping.
  - `viewswitch` mode (11 checks) covers: rows only in the showing view, selection kept across view switches and
    F5, grouping (virtualized: 77 of 1,520 rows created), and quick filter.
  - `newfolder`, `renamejump` and `fitcolumns` still pass.

## 2026-11-25 (later) — Data lives in AppData; Settings → Clear Temp Files

Up to 1.2.7 a copy in a writable folder kept `Data`, `Logs` and `Cache` next to the exe. Moving, deleting or
downloading the exe again started from empty favorites.
- **Where:** `AppPathsService` now puts the data in `%LOCALAPPDATA%\OrbitFileManager` (`DefaultAppDataRoot`). The
  exe folder gets nothing.
  - **Portable mode:** an empty `portable.txt` next to the exe keeps the old layout (`IsPortable`).
  - **Fallback:** if AppData cannot be created, the data goes next to the exe.
  - `IsPortableWritable` is gone. The updater uses `CanWriteInstallFolder`, a lazy write probe of the exe folder,
    so in-place updates still work while the data is in AppData.
  - `new AppPathsService(root)` still keeps everything inside `root` (tests); `new AppPathsService(install,
    appData)` is the real layout with both folders given. DI uses a factory (`new AppPathsService()`).
- **Bringing old data over:** `PortableDataMigration.Run(<exe>\Data, <AppData>\Data)` runs at start when not
  portable.
  - Files AppData lacks are copied.
  - `favorites.json` present in both gets the missing favorites added; the same folder in a different case or
    with a trailing `\` counts as the same favorite.
  - Any other file AppData already has is kept.
  - `*.tmp` files are skipped.
  - The source folder is never changed or deleted. It is recorded in `Data\migrated-from.txt`, so each folder is
    read once and a favorite removed later does not come back.
  - App.OnStartup logs what was brought over (`Storage` category).
- **Clear Temp Files:** a new "DATA & TEMP FILES" section in Settings shows the data folder and the temp size,
  with a Clear Temp Files button that asks first. `TempFilesService` deletes:
  - `%TEMP%\OrbitFileManager-update` (downloaded updates);
  - everything in `Cache`;
  - `orbit-*.jsonl` logs except today's;
  - `*.tmp` in Data older than 1 minute;
  - sibling folders of the running build's `%TEMP%\.net\<app>\<bundle>`. The running folder is found from the
    loaded `wpfgfx_cor3.dll` and only when its grandparent is `.net`; a normal dev build skips this part.
  - Never deleted: anything else in Data. Files in use are skipped, and reparse points are not followed.
- **Tests:** `StorageLocationTests` (8): AppData default, favorites surviving a deleted exe folder, portable.txt,
  AppData unusable, one-time migration that leaves the source alone, favorites merge, Clear keeps the right
  files, files in use. 166 tests pass.
- **UI harness:** `settings` mode (9 checks) covers the dialog, confirmation and clearing. The harness bin folder
  has a `portable.txt` so harness runs don't write to the real AppData.

## 2026-11-25 — Drives plugged in or removed show up without a restart

The drive list and folder tree were built at startup (and on F5) only, so a newly plugged external disk needed a
restart.
- **Detection:** `Services/FileSystem/DriveWatcher` raises `DrivesChanged` when one of two things happens:
  - The drive letters change. `Environment.GetLogicalDrives` reads a bitmask with no disk access and is
    checked every 2 s. This covers USB disks and mapped or unmapped network drives.
  - MainWindow's `WM_DEVICECHANGE` hook forwards `DBT_DEVICEARRIVAL`/`DBT_DEVICEREMOVECOMPLETE`. That is instant
    and also covers a card put into a reader that already has a letter. It is debounced 800 ms, then raised
    even if the letters are unchanged.
- **Refresh:** `MainViewModel.RefreshDrivesInPlaceAsync` reads the drives off the UI thread (a dead mapped
  drive can block for seconds) and merges:
  - The drive list is replaced.
  - Tree roots of drives that are still there keep their node, so expanded folders stay expanded.
  - Gone or not-ready roots are removed and new ones inserted in drive order.
  - The status bar says "Drive connected: …" / "Drive removed: …".
  - F5 still does the full rebuild (`RefreshDrivesAndTreeAsync`, off the UI thread since 2026-12-07).
- **Tests:** `DriveWatcherTests` (5). The UI harness `drives` mode simulates a disk with `subst Z: <folder>` (11
  checks): it appears in about 1.2 s, opens, C: stays the same expanded node, and it is removed in about 1.2 s.
  The harness always removes the subst drive.

## 2026-11-19 (night) — Favorites docked at the top of the sidebar

- **Layout:** the sidebar is now a two-row `Grid` (`SidebarRoot`).
  - Row 0 is `FavoritesDock`: header with +, the empty hint, and the list. It sits at the top-left, with a
    hairline under it, and never scrolls away.
  - Row 1 is the old `SidebarScrollViewer` with Quick Access, Workspaces, Drives, Folder Tree and Recent.
- **Many favorites:** they scroll inside `FavoritesScrollViewer`, whose `MaxHeight` is 45% of `SidebarRoot`
  (`MultiplyConverter`, parameter 0.45). The rest of the sidebar keeps its room.
- **Unchanged:** drag-drop (`FavoritesSection_DragOver/Drop`) and the favorite context menu. The folder tree still
  forwards the mouse wheel to `SidebarScrollViewer`.
- **Tests:** UI harness `favdock` mode (8 checks): empty hint, dock at the sidebar's top-left, favorites stay put
  while the rest scrolls 1120 px, 30 favorites stay within 45% and scroll inside.

## 2026-11-19 (evening) — File Operation Queue shows one bar

- **What it shows:** the queue panel shows a single job by default, `FileOperationQueue.CurrentJob`: the one
  running or paused, else the next one waiting, else the newest. `Jobs` is newest first, so the next waiting job
  is the last queued one. `CurrentJob` is re-raised from `RecalculateActiveCount`, which runs on every insert,
  removal and status change.
- **Toggle:** the header button `QueueShowAllButton` reads "Show all (N)" / "Latest only" and switches
  `MainViewModel.ShowAllQueueJobs`. It is per session, not saved, and only visible with more than one job
  (`CountAboveToVisibilityConverter`, Threshold 1).
- **Template:** the job row is one shared `DataTemplate` (`QueueJobTemplate` in `MainWindow.xaml` resources), used
  by the one-bar `ContentControl` and the full `ItemsControl`. Hover still lists every file.
- **Tests:** UI harness `queuebar` mode (10 checks):
  - The default and the newest job when idle.
  - A paused running job beats a newer waiting one.
  - Show all / Latest only.
  - Clear Finished empties it.

## 2026-11-19 (later) — Rename / New Folder no longer jump the Details list sideways

User report: after Rename or New Folder the list often ends up scrolled to the far right. The 1.2.1 fix
(`ScrollIntoViewVertically`) was only ever tested from horizontal offset 0. Starting from a scrolled-right list
(as a user who scrolled to see the dates), v1.2.3 still jumped to 445/445 px or back to 0. The UI harness
`renamejump` mode measures this. It runs 9 cases (New Folder landing above/below, rename in place, rename to
top/bottom, focus returning to the list, End/Home) in single/dual pane, starting at 0, 60, 120 or 200 px. It
checks the offset at every rendered frame (`CompositionTarget.Rendering`), and that the selected row is
vertically in view.

Three causes, three fixes:
1. `BrowserTabViewModel.ApplyCollectionGrouping` cleared `GroupDescriptions` after every reload, even with grouping
   off. That rebuilds the whole list and produced the far-right jumps (445 px). It now does nothing unless
   grouping really changes.
2. A reload empties and refills the list. In one layout pass the extent collapses to ~10 px although all rows
   are there, so WPF clamps the offset to 0.
   - `BrowserPaneControl` remembers the offset when a reload starts (`IsLoading`) or a selection is pushed back.
     Until 1–3 s after it settles, any sideways move is put back (`KeepGuardedHorizontalOffset`).
   - The value is set straight on the row panel (`SetHorizontalOffset`), not through `ScrollToHorizontalOffset`,
     which is queued and let a frame through.
   - Mouse down, mouse wheel and Left/Right keys in the list end the guard. Opening another folder, switching
     tabs or switching view resets the remembered offset to 0, as before.
3. `Controls/DetailsRowsPanel` (the Details `ItemsPanel`, a `VirtualizingStackPanel`) re-implements
   `IScrollInfo.MakeVisible`: a bring-into-view request is narrowed to a 1 px strip at x = 1 in panel coordinates.
   The rows are arranged shifted by the offset, so that strip is always visible and only the vertical part
   remains. Do not "undo" the offset after `base.MakeVisible` instead: WPF retries the request and the UI thread
   hangs in a layout loop (seen in the harness). Viewport-relative x values land 2 px off.

Result: every rename / New Folder case ends at the starting offset in all setups; old code fails 7 cases from
200 px. Left over: End/Home still nudge 2 px (WPF keyboard navigation aligns the row edge through
`ScrollToHorizontalOffset`, not `MakeVisible`). In about 2 of 10 runs one rendered frame showed offset 0 before the
guard put it back. The harness now exits with code 99 after `HARNESS_TIMEOUT_S` (default 240 s), so a hung
layout cannot block a run.

## 2026-11-19 — "Fit columns to pane": Details without side scrolling

Dual-pane Details always scrolled sideways: the non-Name columns add up to 564 px and Name keeps at least 200 px,
so any pane narrower than about 780 px overflowed.
- **Switch:** a toolbar toggle next to the view modes (`FitColumnsToggle`, icon `IconFitColumns`) and the first
  item of the column-header right-click menu. It is `MainViewModel.FitDetailsColumns` /
  `ToggleFitDetailsColumnsCommand`, saved as `AppSettings.FitDetailsColumns` (default off).
- **Layout:** `Controls/DetailsColumnFitter.Fit(available, columns)` is pure and unit-tested. As the pane narrows:
  1. Preferred widths, and Name gets the rest.
  2. The other columns shrink evenly towards their minimums so Name keeps 200 px.
  3. Every other column at its minimum, and Name drops towards 120 px.
  4. Columns drop out in `DropOrder` (Attr, Created, Ext, Type, Size, Modified last).
- **Numbers:** `BrowserPaneControl.ColumnFit` holds preferred/min/drop order. Dates have a 108 px minimum
  ("2026-11-19 10:01" is 93 px plus 12 px padding), so a date is never cut off; Type and names end in "…".
- **In the pane:** fit mode sets the Details `ScrollViewer.HorizontalScrollBarVisibility` to Disabled.
  `FitAllColumns` runs on resize, viewport changes and column visibility changes. A dragged non-Name column keeps
  its width as its new preferred width (`_fitPreferredWidths`); Name always takes what is left. With the mode off,
  the old `FitNameColumn` behaviour is unchanged.
- **Tests:** `DetailsColumnFitterTests` (8 cases, including a 0–2000 px sweep). The UI harness `fitcolumns` mode
  checks five pane widths, 1284 to 319 px (single/dual, splitter 75/25 and 50/50, side panels on/off): no extent
  beyond the viewport, Name ≥ 120, dates whole, a dragged column, toggle on/off and the saved setting. Note that
  Farm01's screen is 1280 px wide and a window cannot grow beyond it, so vary pane widths with the splitter and
  panels, not `Win.Width`.

## 2026-11-17 (later) — Busy clipboard no longer crashes Ctrl+C; queue rows list their files

**Clipboard.** Ctrl+C showed "An unexpected error occurred: OpenClipboard Failed (0x800401D0 CLIPBRD_E_CANT_OPEN)".
- Cause: only one program can have the clipboard open. Clipboard history, RDP clipboard sync and clipboard managers
  open it right after each change. WPF's `SetDataObject(copy: true)` retries `OleSetClipboard` for 1 s and
  `OleFlushClipboard` for only about 0.1 s, then throws, and the exception reached `App.DispatcherUnhandledException`.
- `Utilities/ClipboardAccess`: every clipboard call goes through `TryRunAsync` / `TryGetAsync`:
  - Checks `IsFreeNow()` first and waits asynchronously, about 2.5 s in all, so WPF's own sleeping retry loop never
    freezes the window. Measured longest UI pause while waiting: 47 ms.
  - Gives up with a status-bar message (`BusyMessage`) instead of the dialog. Other errors still throw.
  - Callers: Copy, Cut, Paste (incl. the clear after a cut-paste), Copy Full Path / Filename / Relative Path, and
    the Checksum dialog.
  - `FileOperationService.SetClipboardFilesAsync` / `GetClipboardFilesAsync` replace the sync versions.
  - Commands are now `CopySelectedAsync`, `CutSelectedAsync`, `CopyFullPathAsync` and so on; the generated command
    names are unchanged.
  - `MainWindow` sets `e.Handled` before awaiting Ctrl+C/X/V and Ctrl+Shift+C.
- `IsFreeNow` must open the clipboard with a real window (a hidden `HWND_MESSAGE` `HwndSource`). Measured:
  opened with no window, `OpenClipboard(NULL)` can succeed while another process holds the clipboard the same way,
  and the following `CloseClipboard` ends that process's open.
- Tests: `ClipboardAndQueueTooltipTests` (retry, give-up after 2–3 s, no WPF call while held, other errors
  surface).
- The UI harness `clipboard` mode has a separate PowerShell process hold the clipboard:
  - 5 s hold: a message after 2.5 s, no dialog, UI responsive.
  - A plain WPF call fails with the user's exact error.
  - Ctrl+C with a 1.5 s hold and Ctrl+V with a 1 s hold both succeed once the clipboard frees.

**Queue row hover.** Hovering a job in the File Operation Queue shows `FileOperationJob.ItemsToolTip`:
- Copy/Move and the item count, the source folder ("several folders" when mixed) and the destination.
- Every item, with "→ new name" for a renamed copy (Keep both, same-folder copy), "(skipped)", "(failed)",
  "(waiting)" or "(not done)". At most 30 lines, then "…and N more".
- The queue records each outcome with `RecordItem(source, JobItemOutcome, target)` on the UI thread;
  `CreatedPaths` is now filled from it.

`SingleFileUpdateTests.FolderScript_CopiesTheBuildAndKeepsUserData` used to fail now and then; fixed 2026-11-19.
- Cause: its old and new exe were both 7 bytes and written within one clock tick. robocopy then classes the
  exe as "modified" (same size and write time, different change time) and skips it without `/IM`; `/IS /IT` do
  not cover that class. Seen with robocopy `/L /V`.
- The test now uses builds of different sizes, as real ones are. The updater script is unchanged.
- The folder (robocopy) path is only used for folder-style packages; releases are a single exe, installed with
  `copy` + `move`.

## 2026-11-17 — New Folder no longer scrolls Details sideways; copied items stay selected

**Sideways jump.** After New Folder, a copy or any reload, the Details list could jump almost to its right end, so
the Name column disappeared.
- Cause: a reload replaces the item instances, so `BrowserPaneControl.SyncSelectionIntoActiveList` re-selects the row
  and calls `ScrollIntoView`. For a row that has no container yet (below the visible rows), WPF also scrolls
  horizontally to the row's far edge. Measured with a 1000 px window: 372 of 389 px after New Folder (the watcher
  reload right after it), 387 after a copy.
- Fix: `ScrollIntoViewVertically` keeps the Details horizontal offset. It restores it right away, at `Loaded` and at
  `ContextIdle`, because the shift can land in a later layout pass. A 2 px nudge is undone in the same pass.

**Copied items selected.** Ctrl+V, drag-drop and the copy/move-to-other-pane commands all go through
`FileOperationQueue`.
- `FileOperationJob.CreatedPaths` lists every top-level item a job wrote. With "Keep both" or a same-folder copy
  that is the renamed copy.
- `OnJobFinishedRefresh` now receives the job. `MainViewModel.RefreshAffectedTabsAsync(folder, paths)` makes every
  tab showing the destination select exactly those items; other tabs keep their selection. The direct
  `RunFileTransferAsync` path does the same with `FileOperationResult.CreatedOrUpdatedPaths`.
- Reloads keep the whole selection: `RefreshAsync(preserveSelection: true)` used to keep only `SelectedItem`, so a
  watcher reload cut a multi-selection down to one item. `NavigateAsync` / `ApplyFilterAndSort` now take a list of
  paths, and the first one that exists becomes `SelectedItem`. Sorting keeps the whole selection too.
- Tests: `SelectionAfterTransferTests` (created paths incl. Keep both, multi-selection kept across a reload, explicit
  paths with a missing and a differently-cased one). The in-process UI harness, New Folder through the real name
  dialog with 80 folders, copy, wait for the watcher reload, then F5, passes 11 checks; the old code fails 7.

## 2026-11-12 — 1.2.0: tabs survive crashes, single-file exe

**Crash-safe tabs.** Before, `sessions.json` was written only in `Window_Closing`, so a crash, a forced kill or a
Windows restart (WPF does not raise `Closing` when the session ends) lost every tab. Restore also dropped tabs whose
folder was missing and called `Directory.Exists` on the UI thread, which stalls for many seconds on an offline share.
- `SessionAutoSaver` (Services/Settings): `RequestSave()` debounces 750 ms; a 10 s timer catches unreported changes
  (selection, history). The state is built on the UI thread; serialising, comparing and writing run on the thread
  pool, and nothing is written when only `SavedAt` would change. Started at the end of `InitializeAsync`, so a
  half-restored session is never saved. `MainViewModel` triggers it from pane `Tabs` changes, `ActiveTab`, layout
  properties and per-tab properties (`SessionTabProperties`; tabs are re-synced on every collection change).
- `SessionService` writes `sessions.json.tmp` with `WriteThrough` + `Flush(true)`, then `File.Replace` (main → `.bak`),
  falling back to copy + move on volumes without ReplaceFile. Writes are numbered (`NextSequence()` on the UI thread)
  and serialized by a lock, so an older background write never lands after a newer one or after the final save.
  `LoadSessionWithRecovery()`: main → `.bak`; a damaged main (bad JSON, empty, NUL-filled, `null`) is renamed to
  `sessions.json.corrupt-<time>` and never rotated into the backup. `AppSessionState.Sanitize()` repairs null panes,
  blank tabs and bad indexes. The status bar says when tabs came from the backup or could not be restored.
- `App.OnSessionEnding` saves window + session (`MainWindow.SaveWindowAndSession`) on sign-out, restart or shutdown.
- `TabSessionState` gained `SelectedPath`, `BackHistory` and `ForwardHistory` (oldest first, 50 per direction).
  Older files load unchanged. `BrowserPaneViewModel.ToSessionState` now counts the active index among the saved tabs
  (search tabs are skipped; before, an active tab after a search tab restored the wrong tab).
- Restore (`BrowserPaneViewModel.RestoreSessionAsync(state, fallback, waitForLoads)`): every tab is created at once
  with `PrepareForRestore` (title, label, breadcrumbs, history; no disk I/O), then all folders load in parallel,
  active tab first. Startup passes `waitForLoads: false`. Until its first load finishes a tab reports its saved path
  and selection, so an autosave in the meantime loses nothing.
- Unavailable folders: `BrowserTabViewModel.IsUnavailable` (the tab's own folder failed to load). The tab keeps the
  path, shows a rose warning icon in its pill and a banner with **Retry** (= F5) and **Open nearest folder**
  (`FindNearestExistingFolderAsync`, off the UI thread; a locked tab opens it in a new tab). `NewTabAsync` no longer
  probes an unavailable tab's path, and `UpdateDriveSpaceSummary` reads `DriveInfo` off the UI thread.
- Tests: `SessionPersistenceTests` (20 cases: atomic save + backup, round trip, old format, five kinds of damaged
  file, missing main, both damaged, sanitising, write ordering, 40 parallel writers, autosave timing on a real
  Dispatcher, restore of missing/offline folders, nearest folder, history and active index).

**Single-file exe.** Releases now ship one self-contained `OrbitFileManager.exe` (155 MB; zip 63 MB, was 67 MB):
`-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded`, also set in a
`PublishSingleFile` property group in the csproj. Compression is off (measured: 69 MB exe but +120 ms start and
+100 MB RAM, zip unchanged). Warm start ~580 ms vs ~500 ms for the folder build.
- Checked for single-file breakage: no `Assembly.Location` use; `AppContext.BaseDirectory` is the exe folder, so
  `Data/Logs/Cache` stay beside the exe; WPF native DLLs are unpacked to `%TEMP%\.net\OrbitFileManager\<id>`.
- Old (1.1.x) updaters download the same zip name, extract it and robocopy `OrbitFileManager\OrbitFileManager.exe`
  over the old folder. Verified that the single exe runs there and loads nothing from the ~470 old files.
  `InstallLayoutService.CleanUpAsync` (started from `App.OnStartup`) then deletes them: single-file build only, only
  when `OrbitFileManager.dll` is beside the exe, only the names in `Services/Updates/LegacyFolderFiles.txt` (union of
  the 1.1.0–1.1.8 zips, embedded), never the exe, `Data`, `Logs`, `Cache` or anything else; emptied language folders
  go too. It also removes extraction folders of older versions unless a running Orbit still has them loaded (each is
  renamed first, which Windows refuses while a DLL inside is loaded).
- New updater (`UpdateService.BuildInstallScript`): a package holding only the exe is installed by copying it to
  `<exe>.new` and renaming it over `Environment.ProcessPath` (so a renamed exe works), retried 15 times, else
  "failed copy". Waiting uses the PID, not the image name. Folder packages still use robocopy.
- `tools/release.ps1` publishes single-file, refuses to continue unless the publish folder holds exactly the exe with
  the right version, and uploads the zip, `.sha256` and the bare `OrbitFileManager.exe`.
- Tests: `SingleFileUpdateTests` (10 cases; the install scripts really run under cmd, with a Thai/`%`/`&` folder
  name, a renamed exe, a lock that clears and one that does not, PID waiting, and the robocopy path).

**Verified on the released 1.2.0 (134/134 tests).** Farm01 has no machine-wide .NET and none of these runs set
`DOTNET_ROOT`, so the exe needs no installed runtime.
- Crash proof with the real exe (UI Automation; the RDP session is locked): seeded six tabs (pinned, locked, labels,
  views, sort, selection, history, a deleted folder, an offline `\\192.0.2.1\...` share). The window was up in 0.7 s
  (1.7 s on the very first start, which unpacks the native DLLs). Pressed + via UIA; the new tab was on disk about
  0.8 s later. After `taskkill /F` and a restart the re-saved state was identical. A `sessions.json` cut in half
  came back from `.bak`, with the status-bar message and `sessions.json.corrupt-*`.
- In-process harness renders: warning icons on unavailable tabs, banner with Retry / Open nearest folder. The
  offline share took 17.5 s to fail and the UI stayed responsive.
- Update 1.1.8 to 1.2.0 through 1.1.8's own updater (the v1.1.8 zip, SHA-256 checked against GitHub): 13 s from
  Install to restart. Afterwards only `OrbitFileManager.exe`, `Data`, `Logs` and `Cache` were left (466 files removed,
  0 failed), "Update installed ok 1.2.0" was logged, and the tabs were kept. UIA note: the status-bar badge's
  automation name is its tooltip, "Download and install the new version" (toolbar style); the dialog button is
  `InstallButton`.
- Single exe to single exe: this code built as 1.1.99 and renamed `Orbit File Manager (old).exe` updated itself to
  the released 1.2.0 under the same name ("1 file(s) copied / 1 file(s) moved", no `.new` left, tabs kept).
- Not tested: a real Windows restart or shutdown (`OnSessionEnding`), a mapped drive letter whose NAS is offline (the
  UNC case is covered), and a PC with AppLocker rules that block `%TEMP%` (the single-file host unpacks the WPF
  DLLs there; `DOTNET_BUNDLE_EXTRACT_BASE_DIR` can move that). Left alone then (fixed 2026-12-07): the sidebar's drive
  list asked each drive `IsReady` on the UI thread at startup.

## 2026-11-06 — Sorting, type-to-select, and mixed transfer replacement

- Natural name sorting puts `_` before digits and letters, retaining numeric ordering and directories first.
- All five browser lists use WPF `TextSearch` against `FileEntryItem.Name`: type a prefix to select and scroll,
  or repeat the first character to cycle matching items. Verified with routed text input, including `_` and Thai.
- Both transfer paths clear the destination's read-only attribute before a same-volume overwrite move, matching
  staged-copy behavior. Regression tests verify SHA-256 for a folder plus sibling MP4s in both selection orders,
  through the queue and direct service, including equal sizes/timestamps and read-only destinations.
- Thumbnail cache keys include size and modified time. Operation refreshes invalidate the cache even for
  replacements with identical metadata; a generation prevents in-flight loads from restoring an obsolete entry.
  Shell thumbnail and media property COM wrappers are released immediately so preview work does not retain them
  until GC. A real MP4 preview was checked for immediate exclusive file access.
- Follow-up: user confirmed the destination MP4 plays the old content after local-to-NAS copy with Apply to all.
  Reproduced this partial-success pattern by holding the destination MP4 open without delete sharing: the folder
  copies but the final staged rename fails. `FileTransferCommit` now retries replacement access/sharing failures
  for up to 3 seconds, supports cancellation/pause, and retains the old destination on failure. Both transfer paths
  use it. Queue rows show the failing file and error details, rather than only an error count.
- Validation: Release build and 81 xUnit cases pass, including transient locks, persistent locks, and cancellation.
  A separate WPF harness verifies text input in all five views. A real-MP4 harness verifies local-to-local and
  local-to-loopback-SMB/UNC copy, through both transfer paths, with preview, a temporary reader, Apply to all, and
  SHA-256 checks. The user's specific NAS destination was not available for verification.

## 0. Claude pass — 2026-11-03 (Section 2 bug is FIXED)

**CancellationTokenSource crash.** The dialog the user saw came from `MainViewModel.Dispose()` (window close)
calling `Cancel()` on the `_previewCts` that `RefreshPreviewAsync(null)` had already disposed. The same leftover
also froze the preview pane after the first folder change: every later `RefreshPreviewAsync` faulted silently.
Fix: new `Utilities/CancellationHelper.cs` (`Replace` / `CancelAndClear` / `Release` / `SafeCancel`). Replacing
a source only cancels it; the operation that created it disposes it in its own `finally`. Applied to all 9 fields.
Superseded dialog runs no longer reset the UI of the newer run. `StructuredLogger` now writes `stackTrace`.

**UI fixes**
- Details view: Name column fills the free width (min 200, stops auto-fitting once the user drags it), tighter
  default widths for the other columns. At 1420 px nothing overflows anymore. Long names and dates show "…".
- Selection: the visible list now always shows the tab's selection after a view switch or reload (F5, view
  change, file watcher). Before, the status bar said "1 selected" while no row was highlighted, so Delete acted
  on an invisible item. Switching back to Details no longer leaves the rows scrolled to the far right.
- Breadcrumb keeps the current folder in view (it used to show the drive root and cut off the end).
- Toolbar: right group (view modes, theme, Settings) is laid out first so it is never clipped. Text labels hide
  automatically when the window is too narrow (dual-pane at the default width).
- Dark theme: implicit `ScrollViewer` + `GridView.GridViewScrollViewerStyleKey` styles (no white scrollbar corner),
  dark `ComboBox`/`ComboBoxItem` and `TabControl`/`TabItem` styles. Toolbar buttons expose their tooltip as the
  UI Automation name.
- Large Icons / Thumbnails tiles are top-aligned (icons line up). Thumbnails no longer upscale 32 px icons into
  blurry blobs. Large-icon size line no longer clipped.
- Folder Size Analyzer: `FolderAccentBrush` was never defined (folder icons invisible) and rows did not stretch
  (usage bars had zero width). Dialog lists now use `ModernFileListItemStyle`. Checksum dialog is tall enough
  for all four hashes. Batch Rename preview columns fit.
- `ThemeService` uses assembly-qualified pack URIs, so a theme swap also works when the app is hosted by a
  test harness.

Verified with `dotnet test` (47/47) and an in-process UI harness that hosts `App`, drives `MainViewModel` and
renders windows with `RenderTargetBitmap`. Mouse and keyboard injection does not work over the locked RDP session.

**Second pass (same day): address bar, orange redesign, logo**
- Address bar: clicking its empty area now enters path editing. `BreadcrumbScrollViewer` filled the bar, hit-tests
  its whole area and handled the click, so only the 2 px padding strip worked. The handler is now on
  `PreviewMouseLeftButtonDown` and the ScrollViewer is not focusable.
- Rectangle (marquee) selection: `Controls/MarqueeSelector.cs`, wired in `BrowserPaneControl` (`ArmMarquee` /
  `TrackMarquee` / `FinishMarquee`). Starts on empty space in every view, and in Details on any column except
  Name (the `NameCell` DockPanel still starts a file drag). Ctrl toggles, Shift adds, dragging past the edge
  auto-scrolls. Tile views compare item bounds; Details is virtualized and selects a row-index range.
- Dual-pane splitter: 8 px bar with a hairline and grip (`VerticalPaneSplitterStyle` /
  `HorizontalPaneSplitterStyle`) that turns orange on hover and drag; double-click splits evenly. The position is
  kept per orientation in `VerticalSplitRatio` / `HorizontalSplitRatio` and saved with the session.
- Compare Folders is a toggle (`IsComparingPanes`): the second press clears the highlights. While it is on,
  loading a folder in either pane re-compares; leaving dual pane ends it.
- The + (new tab) button sits right after the last tab, browser style (`Controls/TabStripPanel.cs`). When the
  tabs overflow, the tab list scrolls (pixel scrolling, so the last tab ends flush) and + stays at the right edge.
- Tools > Check for Updates always answers with a window: the update offer, "You have the latest version", or an
  error. The check itself gives up after `UpdateService.CheckTimeout` (30 s); the HTTP clients keep their
  10-minute timeout for the package download.
- Auto-refresh (folder watcher in `BrowserTabViewModel`, "Folder watching" section):
  - A change that arrives while the list is loading queues one more reload (`_refreshAfterLoad`) instead of being
    dropped. Reloading the same folder keeps its watcher (`EnsureWatcher`), so there is no unwatched gap.
  - During a long copy the reload debounce (350 ms) is never pushed back more than `RefreshMaxDelayMs` (1.5 s),
    so files show up as they land.
  - `Changed` events update size and modified time in place, about once a second, without a reload.
    `FileEntryItem.SizeBytes` / `FormattedSize` / `ModifiedTime` are now settable and raise change notices.
  - A watcher `Error` (buffer overflow, dropped share) replaces the watcher off the UI thread, retrying every 5 s,
    then reloads. The buffer is 64 KB, the most a network share accepts.
  - `DirectoryLoadResult.FolderStampUtc` is the folder's last-write time read before listing. Right after a new
    watcher starts it is compared once. On network paths (UNC or mapped) it is compared every 5 s, because a
    share can stop sending change notices without an error, or never send them for changes made on the server.
  - The UI harness `autorefresh` mode covers all of this, including a loopback `\\localhost\C$` share. 18 checks;
    the old code fails 7.
  - The slow big-folder load noted here was fixed on 2026-11-26 (see that section).
- Theme: "Graphite & Signal Orange". Accent `#FF7A1A` on warm graphite in dark mode, `#EA580C` on zinc greys
  in light mode. Accent buttons use dark ink (`AccentForegroundBrush` `#1A1108`). Danger is rose so it never
  reads as the accent.
- Accent presets (Settings > Appearance > Accent, saved as `AppSettings.Accent`):
  - Six presets: Signal Orange (default), Orbit Blue, Lagoon Teal, Nebula Violet, Aurora Green, Graphite Mono.
    They are defined in `Services/AccentPalettes.cs`.
  - Each preset has one base colour per mode. Hover, selection, tab glow and button ink are derived from it, and
    the ink is dark or white, whichever has more contrast.
  - In dark mode each preset also brings its own greys (cool slate for blue, plum for violet, and so on).
    Light mode keeps the zinc greys for every preset.
  - Orange adds nothing: its colours are DarkTheme.xaml / LightTheme.xaml as hand-tuned. Any other preset is an
    extra ResourceDictionary that `ThemeService.ApplyTheme(mode, accent)` inserts right after the base theme.
  - The dialog previews the mode and accent live; Cancel puts the saved ones back (`WpfUserDialogService`).
  - `AccentPaletteTests` check contrast for every preset: button text 4.5:1, accent on the list background 3:1.
  - The UI harness `accents` mode tests preview, Cancel and Save, and renders a contact sheet of all 12 looks.
  - The exe icon stays orange.
- Signature: the selected row shows an orange rail on its leading edge (in `ModernFileListItemStyle`) instead
  of an outline box. The selected tab of the active pane glows orange (`ActiveTabGlowBrush` /
  `ActiveTabGlowBorderBrush`, fading into the toolbar colour). In dual-pane mode the other pane's selected tab
  stays plain, so the glow also marks the active pane; there is no full-width active-pane line any more.
- Toolbar: navigation, view modes and panel toggles sit in recessed segments (`ToolbarSegmentStyle`).
  Size/date columns use tabular numerals. Drive bars turn rose at 90%+ usage (`DriveEntryItem.IsNearlyFull`).
- Logo: a folder circled by a tilted orbit ring with a satellite. Shapes `Logo*` in `Resources/Icons.xaml`;
  toolbar mark in `MainWindow.xaml`; `Resources/OrbitFileManager.ico` (16–256 px, PNG entries) is the exe
  `ApplicationIcon` and the window icon. The .ico was rendered from the same geometries by the UI harness;
  regenerate it the same way if the shapes change.

**Third pass: Move to Recycle Bin speed**
- `FileOperationService.DeleteItemsAsync` called `Microsoft.VisualBasic` `DeleteFile`/`DeleteDirectory` once per
  item, about 31 ms of shell work each. Recycle Bin moves are now sent as one `SHFileOperation` per batch of 250
  (cancel and progress still work between batches). It now adds `FOF_WANTNUKEWARNING`, so an item that cannot go
  to the bin prompts instead of being destroyed silently. Junctions are still removed link-only, one by one.
- `MainViewModel.ExecuteDeleteAsync` no longer reloads every open tab and rebuilds the drive list and folder tree
  (which also collapsed the tree). It removes the deleted rows via `BrowserTabViewModel.RemoveEntries`, using
  `FileOperationResult.RemovedPaths`. Sidebar drive bars refresh on F5.
- Measured through the real Delete command on the dev PC: 64 items went from 2.0 s to 0.86 s; 304 items take 2.05 s
  (about 9–10 s with the old per-item calls).

## 1. Project Overview & Current State

**Orbit File Manager** is a native Windows 10/11 x64 desktop File Explorer alternative built with **C#**, **WPF / XAML**, and **MVVM** (`CommunityToolkit.Mvvm` 8.3.2 + `Microsoft.Extensions.DependencyInjection` 8.0.1).

- **Target Framework**: Centralized in `Directory.Build.props` via `<OrbitTargetFramework>net8.0-windows</OrbitTargetFramework>` (matching the host machine's installed **.NET SDK 8.0.425**; switchable in 1 line to `net10.0-windows` if .NET 10 SDK is installed).
- **Automated Tests**: **47/47 xUnit tests passing** (`dotnet test OrbitFileManager.sln`). All tests run in isolated `%TEMP%` subdirectories and clean up in `Dispose()`.
- **Portable Storage**: `AppPathsService` stores `Data/`, `Logs/`, and `Cache/` beside `OrbitFileManager.exe` when writable, with automatic fallback to `%LOCALAPPDATA%\OrbitFileManager`.
- **Recent Fix Applied**: Fixed horizontal `ScrollBar` jumping to the right in `DetailsListView` during Dual-Pane folder navigation (`Controls/BrowserPaneControl.xaml.cs`: `DetailsListView_RequestBringIntoView` + `ResetScrollToLeftAndTop` wired to `BrowserTabViewModel.FolderNavigated`).

---

## 2. Priority #1 Bug to Fix Immediately

### Symptom (Reported by User with Screenshot + Log Entry)
Modal error dialog from `App.DispatcherUnhandledException`:
> **Orbit File Manager**
> `An unexpected error occurred:`
> `The CancellationTokenSource has been disposed.`

Logged in `Logs/orbit-20261103.jsonl`:
```json
{"timestamp":"2026-11-03T12:56:48.3979347+07:00","level":"ERROR","category":"App","message":"Unhandled UI exception.","exceptionType":"ObjectDisposedException","exceptionMessage":"The CancellationTokenSource has been disposed.","context":null}
```

### Exact Root Cause #1 (`MainViewModel.RefreshPreviewAsync`)
In `src/OrbitFileManager/ViewModels/MainViewModel.cs` (lines **1828–1859**):
```csharp
private async Task RefreshPreviewAsync(FileEntryItem? selected)
{
    _previewCts?.Cancel();
    _previewCts?.Dispose();
    // BUG: _previewCts is NOT set to null here!

    SelectedItemNote = selected is not null
        ? (_metadataService.GetMetadata(selected.FullPath)?.Note ?? string.Empty)
        : string.Empty;

    if (!ShowPreviewPanel || selected is null)
    {
        CurrentPreview = new FilePreviewData { Kind = PreviewKind.None };
        return; // <-- Returns early while _previewCts still points to the DISPOSED instance!
    }

    var cts = new CancellationTokenSource();
    _previewCts = cts;
    ...
```
**Reproduction sequence**:
1. User clicks any file -> `_previewCts` is allocated.
2. User changes folder or clicks empty space (`selected == null`) -> `RefreshPreviewAsync(null)` calls `_previewCts.Cancel()` and `_previewCts.Dispose()`, then **returns early without setting `_previewCts = null`**.
3. User clicks the next file -> `_ = RefreshPreviewAsync(selected)` calls `_previewCts?.Cancel()` on the **already-disposed** `CancellationTokenSource`, throwing `ObjectDisposedException` on an unawaited task (`NotifyActiveSelectionChanged`), which triggers `DispatcherUnhandledException`!

### Exact Root Cause #2 (Concurrent `cts.Token` Access Across All 9 Replaceable CTS Fields)
Across the ViewModels and Dialogs, the pattern:
```csharp
_xxxCts?.Cancel();
_xxxCts?.Dispose();
var cts = new CancellationTokenSource();
_xxxCts = cts;
```
disposes the previous `CancellationTokenSource` **immediately** while an in-flight `Task.Run(..., cts.Token)` may not yet have evaluated `cts.Token` (most notably `BrowserTabViewModel.ScheduleDebouncedRefresh` at lines **596–605**, where `_ = Task.Run(async () => await Task.Delay(350, cts.Token))` evaluates `cts.Token` on a ThreadPool thread *after* another `FileSystemWatcher` event may already have called `_watcherDebounceCts?.Dispose()`!). Accessing `.Token` or `.Cancel()` on a disposed `CancellationTokenSource` throws `ObjectDisposedException`.

### Recommended Fix Pattern (Apply Across All 9 Locations Below)
1. Capture `CancellationToken token = cts.Token;` **synchronously before** starting `Task.Run(...)` or `await` calls.
2. Use `Interlocked.Exchange(ref _xxxCts, newCts)` (or `Interlocked.Exchange(ref _xxxCts, null)` when clearing) and only call `SafeCancel(oldCts)` when replacing—**dispose `cts` inside the `finally` block of the async operation that owns it** (only after `await` completes, if `Interlocked.CompareExchange` confirms ownership, or via a small `CancelAndSwap` helper), and catch `ObjectDisposedException` alongside `OperationCanceledException`.
3. Audit all **9 `CancellationTokenSource` fields**:
   - `src/OrbitFileManager/ViewModels/MainViewModel.cs`:
     - `_previewCts` (lines 44, 1828–1859, 1911–1912)
     - `_thumbnailsCts` (lines 47, 875–887, 1917–1918)
     - `_searchCts` (lines 46, 812–815, 1471, 1915–1916)
     - `_operationCts` (lines 45, 1340–1343, 1429–1432, 1470, 1913–1914)
   - `src/OrbitFileManager/ViewModels/BrowserTabViewModel.cs`:
     - `_loadCts` (lines 23, 221–237, 286–289, 652–653)
     - `_watcherDebounceCts` (lines 25, 591–628)
   - `src/OrbitFileManager/Views/Dialogs/ChecksumDialog.xaml.cs`: `_cts` (lines 19, 66–69, 193–199)
   - `src/OrbitFileManager/Views/Dialogs/DuplicateFinderDialog.xaml.cs`: `_cts` (lines 20, 61–64, 215–221)
   - `src/OrbitFileManager/Views/Dialogs/FolderSizeDialog.xaml.cs`: `_cts` (lines 14, 70–73, 128–134)
4. Also enhance `src/OrbitFileManager/Services/Settings/StructuredLogger.cs` to serialize `ex.StackTrace` into the JSONL log entry so any future errors include exact line numbers.

---

## 3. Solution Map & Architecture

```text
OrbitFileManager/
├── Directory.Build.props                 # TargetFramework (net8.0-windows), Nullable, ImplicitUsings
├── OrbitFileManager.sln                  # Solution (App + xUnit Tests)
├── README.md                             # User docs, search grammar, shortcuts, manual test plan
├── HANDOFF.md                            # This engineering handoff document
├── src/OrbitFileManager/
│   ├── App.xaml / App.xaml.cs            # DI container registration & startup/shutdown lifecycle
│   ├── app.manifest                      # asInvoker, PerMonitorV2 DPI, longPathAware
│   ├── MainWindow.xaml(.cs)              # Top toolbar, Sidebar, Single/Dual-pane grid, Preview, Queue bar, Status bar
│   ├── Controls/
│   │   └── BrowserPaneControl.xaml(.cs)  # Reusable browser pane: Tab strip, Breadcrumb/Address, QuickFilter, 5 ListViews, D&D
│   ├── ViewModels/
│   │   ├── MainViewModel.cs              # Top-level coordinator, commands, Dual-Pane sync/swap/compare, Preview, Workspaces
│   │   ├── BrowserPaneViewModel.cs       # Per-pane tab collection, pin/lock/reorder/closed-tab stack
│   │   ├── BrowserTabViewModel.cs        # Per-tab directory loading, history, sorting, quick filter, FileSystemWatcher
│   │   └── FolderTreeNodeViewModel.cs    # Lazy-loaded sidebar folder tree nodes
│   ├── Services/
│   │   ├── FileSystem/
│   │   │   ├── FileBrowserService.cs     # FileSystemEnumerable fast directory scanner + drive listing
│   │   │   └── ShellIntegrationService.cs# Win32 SHGetFileInfo icons/type names + ShellExecuteEx Properties
│   │   ├── FileOperations/
│   │   │   ├── FileOperationService.cs   # Safe staged copy/move, Recycle Bin, symlink protection, Explorer clipboard
│   │   │   ├── FileOperationQueue.cs     # Background transfer worker channel, speed/ETA, Pause/Resume, Cancel
│   │   │   └── BatchRenameService.cs     # Two-phase atomic batch rename + collision check + Undo stack
│   │   ├── Search/
│   │   │   ├── SearchQueryParser.cs      # Boolean AST (AND/OR/NOT, wildcards, name/ext/regex/size/modified/created)
│   │   │   └── FileSearchService.cs      # Async streaming multi-root search + JSON presets
│   │   ├── Preview/
│   │   │   └── PreviewService.cs         # Non-locking Image, 64KB Text, PDF, IPropertyStore Audio/Video, Binary Hex
│   │   ├── Thumbnails/
│   │   │   └── ThumbnailService.cs       # IShellItemImageFactory shell thumbnails + bounded LRU cache
│   │   ├── Productivity/
│   │   │   ├── ChecksumService.cs        # Single-pass streaming MD5/SHA1/SHA256/SHA512 + hash verification
│   │   │   ├── DuplicateFinderService.cs # 3-pass duplicate scanner (Size -> 16KB edge hash -> Full SHA-256)
│   │   │   └── FolderSizeAnalyzerService.cs # Junction-safe recursive folder size & ratio analyzer
│   │   ├── Settings/
│   │   │   ├── AppPathsService.cs        # Portable Data/Logs/Cache path resolver
│   │   │   ├── SettingsService.cs        # settings.json persistence
│   │   │   ├── SessionService.cs         # sessions.json & workspaces.json
│   │   │   ├── FavoritesService.cs       # favorites.json + Quick Access defaults
│   │   │   ├── MetadataStoreService.cs   # item_metadata.json (color tags & item notes)
│   │   │   ├── ShortcutService.cs        # shortcuts.json customizable key bindings
│   │   │   └── StructuredLogger.cs       # Logs/orbit-YYYYMMDD.jsonl writer
│   │   ├── ThemeService.cs               # Dark/Light ResourceDictionary swap + DWM dark titlebar
│   │   └── WpfUserDialogService.cs       # Modal dialog service implementation
│   ├── Views/Dialogs/                    # Settings, BatchRename, AdvancedSearch, DuplicateFinder, FolderSize, Checksum, Conflict, Prompt, Confirm
│   ├── Themes/                           # DarkTheme.xaml, LightTheme.xaml, ControlStyles.xaml
│   ├── Resources/Icons.xaml              # Custom 24x24 vector geometry icons
│   ├── Converters/CommonConverters.cs    # Visibility, Enum, CutOpacity, HexToBrush, RatioToWidth converters
│   └── Utilities/                        # PathValidator.cs, FileSizeFormatter.cs
└── tests/OrbitFileManager.Tests/         # 47 xUnit unit & integration tests across Phases 1–6
```

---

## 4. Suggested Next Improvements & Polish Opportunities

After fixing the `CancellationTokenSource` lifecycle issue above, high-value UX/feature improvements include:

1. **Remember Parent Selection on `Up` / `Back` Navigation**:
   - When navigating *up* (`Alt+Up` / `Backspace`) from `C:\Users\<you>\.claude` to `C:\Users\<you>`, pass `selectPathAfterLoad: previousChildPath` so `.claude` is automatically highlighted, while keeping horizontal scroll pinned at `0` (Left).
2. **Persist Custom Column Widths & Dual-Pane Splitter Ratio**:
   - Save user-resized `GridViewColumn` widths (`Name`, `Ext`, `Size`, `Type`, `Modified`, `Created`, `Attr`) in `AppSettings` and `LeftPane` / `RightPane` splitter star ratios in `AppSessionState`.
3. **Inline Rename (`F2`) in File List**:
   - Optional inline `TextBox` overlay inside the `Name` cell on `F2` (selecting filename stem without extension) as a faster alternative to `TextPromptDialog`.
4. **Native Windows Shell Context Menu Integration**:
   - Optional `"Windows Shell Menu..."` entry invoking `IContextMenu` (`SHBindToParent`) for third-party shell extensions (7-Zip, VS Code, Git).
5. **Tab Visual Indicator for Active Background Search**:
   - Small spinner or match counter badge on `IsSearchTab` pills while streaming search is running, plus a button to stop search directly on the tab bar.

---

## 5. Build, Test & Portable Publish Commands

```powershell
# Build solution
dotnet build OrbitFileManager.sln -c Release

# Run all 47 unit tests
dotnet test OrbitFileManager.sln

# Publish self-contained win-x64 portable folder
dotnet publish src/OrbitFileManager/OrbitFileManager.csproj `
  -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false `
  -o publish/OrbitFileManager
```
