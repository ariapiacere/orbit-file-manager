# Orbit File Manager

**Orbit File Manager** is a modern, native Windows 10/11 x64 desktop File Explorer alternative built with **C#**, **WPF / XAML**, and **MVVM** (`CommunityToolkit.Mvvm`), with an original Fluent-inspired Slate Dark & Daylight Light visual design.

---

## 1. Architecture & Data Layout

- **UI & Presentation**: Native WPF (`PerMonitorV2` high-DPI aware, virtualized `ListView` / `GridView` and a virtualizing wrap panel for the icon views, runtime Dark/Light `ResourceDictionary` switching, Win32 DWM dark titlebar integration).
- **MVVM Layer**: `MainViewModel`, `BrowserPaneViewModel`, `BrowserTabViewModel`, and `FolderTreeNodeViewModel` powered by `CommunityToolkit.Mvvm`.
- **Folder tree**: its own resizable area at the bottom of the sidebar (drag the bar above it; double-click resets; Mini mode hides it). Rows are virtualized, and folders are read off the UI thread, so expanding a folder with 25,000 subfolders shows them in a fraction of a second without freezing the window. Expand arrows are settled in the background (network folders all show one until expanded), and a folder that could not be read (offline share, drive not ready) keeps its arrow and is read again on the next expand. A folder opens when you click it or move to it with the arrow keys, including a second click on the folder already selected. In the tree, `Enter` opens the selected folder (pressing it again while that folder is still opening does not start over); `Delete`, `Shift+Delete`, `F2`, `Ctrl+C` and `Ctrl+X` do nothing there, and `Ctrl+V` pastes only when the tab shows the selected folder (otherwise the status bar says to press `Enter` first).
- **Services Layer**:
  - `FileBrowserService` & `ShellIntegrationService`: Low-allocation `FileSystemEnumerable`, `FileSystemWatcher` external change tracking, `SHGetFileInfo` icons/types, `ShellExecuteEx` native Properties dialog, and Explorer `CF_HDROP` + `Preferred DropEffect` clipboard interop.
  - `FileOperationQueue` & `FileCopier`: every copy and move goes through one background channel worker queue with byte-level progress, transfer speed, ETA, Pause/Resume (`ManualResetEventSlim`), Cancel, conflict resolution (`Skip`, `Overwrite`, `Keep Both` + *Apply to All*), same-drive moves by rename, and staged copies: `CopyFileEx` into a `.{guid}.orbit_part` file (all data streams, so the downloaded-from-the-internet mark stays; attributes, created and modified dates; names up to the 255-character limit), flushed to disk, then renamed into place. Copied folders keep their attributes and dates. Before anything is replaced or deleted, the queue checks file identity (volume serial + file id), so the same folder reached under another spelling (a mapped drive and its `\\server\share` path, a `subst` drive, a junction) or a file in the destination that is the same file (a hard link) is never copied onto itself and then deleted: a move there is skipped, and a copy gets a " - Copy" name.
  - `FileOperationService`: create, rename, delete and the Explorer clipboard. A junction or symbolic link is removed as the link only, never what it points to; other reparse points (cloud-sync placeholders, deduplicated files) are ordinary items (`FileLinks`: the reparse tag's name-surrogate bit). Permanent delete clears read-only on every file and folder inside, hidden and system ones included, so a git repository goes in one go (`FileDeleter`). Shared folders, mapped network drives and removable drives (USB flash drives, memory cards) have no Recycle Bin, so a delete there always asks as a permanent delete (`NetworkPaths.HasNoRecycleBin`), except inside a user's known folder (Documents, Desktop, Pictures…) moved there, which keeps its Recycle Bin as in Explorer; and the status line says what was recycled and what was deleted for good (except an item Windows itself offers to delete for good because it is too large for the Recycle Bin).
  - Paths are taken literally: a name that looks like `%USERNAME%` is that name (only text typed into the address bar or a folder box has `%VARIABLES%` expanded), and names Windows would rewrite, such as `nul` (left behind by some scripts) or a name ending with a dot, are deleted and renamed as they are on disk instead of being mistaken for a device or a neighbouring file. Which names count is asked of Windows itself (Windows 10 also treats names such as `con.h` as devices; Windows 11 does not). Copying or moving such a name, or opening a folder with such a name (Windows would show its neighbour's files), is refused with a message, and nothing is deleted.
  - `BatchRenameService`: Two-column live preview, prefix/suffix/base override, text/Regex replace (with regex timeout protection), capitalization, sequential numbering, character removal, collision & reserved Windows device name validation (each folder read once, so the preview keeps up with typing on thousands of items), two-step execution that gives every item its original name back if any step fails, and verified Undo (`Ctrl+Z`). One rename or undo runs at a time; pressing `Ctrl+M` or `Ctrl+Z` again meanwhile only shows a status message. **Apply Batch Rename** first checks the names (*Checking…*, Cancel still works), then renames (*Renaming…*): the window cannot be closed then and closes by itself when done; a failure keeps it open with the error.
  - `SearchQueryParser` & `FileSearchService`: Boolean AST parser (`AND`, `OR`, `NOT`, parentheses) with streaming incremental results into dedicated search tabs, regex backtracking timeouts, and saved JSON presets. Each search tab runs its own `SearchSession` (spinner on the tab; **Stop search** keeps what was found; closing the tab or opening a folder in it stops the search). Matches reach the window in batches at most every 150 ms, without blocking it, and Delete and other searches keep working meanwhile.
  - `PreviewService` & `ThumbnailService`: `IShellItemImageFactory` shell thumbnails with bounded LRU caching, zoomable/checkerboard image preview (large photos decoded once at preview size; previews wait for a moving selection to settle), non-locking 64 KB text/code preview, PDF header/page visual preview, Windows Property System (`IPropertyStore`) audio/video metadata, and binary PE/hex signature inspection. Thumbnails load in one job per tab, only for the tabs on screen: a tab hidden behind another stops loading them and goes on when it is shown again. A reload keeps the preview (and its zoom) of a file that did not change; `F5` and Orbit's own operations on the file decode it again, and a preview that could not read the file (a locked file, for example) is tried again on the next reload.
  - `ChecksumService`, `DuplicateFinderService`, `FolderSizeAnalyzerService`, `ShortcutService`: Single-pass streaming MD5/SHA-1/SHA-256/SHA-512 calculator, 3-stage byte-exact duplicate finder (its window cannot be closed while it moves the checked files to the Recycle Bin or deletes them; afterwards the tabs showing their folders reload), junction-safe recursive disk usage analyzer, and customizable shortcuts.
  - `MetadataStoreService`: color tags and notes per file or folder (`item_metadata.json`); they move with the item when Orbit renames or moves it. A note saves itself, to the item it was typed for, when you select another item, click outside the note box or close Orbit (**Save Note** still works). If `item_metadata.json` cannot be written, the status bar says so and the note is kept until Orbit closes.

### Where Orbit keeps its data

Since 1.2.0 Orbit is **one self-contained `OrbitFileManager.exe`** (about 155 MB). It runs on any Windows 10/11 x64 PC without installing .NET. (WPF's native libraries, about 8 MB, are unpacked once to `%TEMP%\.net\OrbitFileManager`.)

Since 1.2.8 favorites, settings, tabs and logs live in `%LOCALAPPDATA%\OrbitFileManager`, not next to the exe. Moving the exe, deleting it or downloading it again keeps them.

- **Older copies:** a copy up to 1.2.7 kept a `Data` folder next to the exe. The first start of 1.2.8 brings it over:
  - files AppData does not have yet are copied;
  - favorites missing from AppData are added;
  - the old folder is left as it was.
- **Portable mode:** put an empty file named `portable.txt` next to the exe to keep everything beside it (for example on a USB stick). Orbit also falls back to the exe folder if it cannot create the AppData folder.
- **Settings → Data & Temp Files** opens the data folder and shows how much temporary space Orbit uses: downloaded updates, logs from earlier days, unfinished saves and native libraries of older builds. **Clear Temp Files** deletes them after asking. Only files Orbit itself writes are counted: favorites, settings, tabs and anything else in the data folder (including `Cache`) are never touched.

```text
%LOCALAPPDATA%\OrbitFileManager\     (or the exe folder in portable mode)
├── Data/
│   ├── settings.json         # Theme, columns, toolbar customization, window bounds
│   ├── sessions.json         # Open tabs (folder, pin/lock, label, view, sort, selection, history), panes. Saved continuously
│   ├── sessions.json.bak     # The previous save; used automatically if sessions.json is damaged
│   ├── workspaces.json       # Named multi-pane workspace presets
│   ├── favorites.json        # User pinned favorite folders
│   ├── item_metadata.json    # Per-file/folder color tags & custom notes
│   ├── search_presets.json   # Saved advanced search queries
│   ├── shortcuts.json        # Customizable keyboard bindings
│   └── migrated-from.txt     # Old portable Data folders already brought over (each is read once)
├── Logs/
│   └── orbit-YYYYMMDD.jsonl  # Structured JSON Lines diagnostic logs
└── Cache/                    # Runtime cache directory
```

### Tabs survive crashes and restarts

Open tabs are saved about a second after any change (opening, closing, moving or pinning a tab, changing folder, view or sort) and every 10 seconds, not only when Orbit closes. A crash, *End task*, a forced kill or a Windows restart loses at most the last second. Each save is atomic: it is written to `sessions.json.tmp`, flushed to disk, then swapped in, and the file it replaces is kept as `sessions.json.bak`. A damaged `sessions.json` (for example after a power cut) is renamed to `sessions.json.corrupt-<time>` and the tabs come back from the backup.

On start every saved tab comes back, including tabs whose folder is gone or offline (a deleted folder, a NAS or mapped drive that is not connected yet). Those tabs show a warning icon and a banner with **Retry** and **Open nearest folder**. Folders load in the background, so a slow or offline network path never holds up startup.

---

## 2. Build, Test & Portable Publish Commands

> **SDK Note**: `<OrbitTargetFramework>` is centralized in `Directory.Build.props` (currently targeting `net8.0-windows` to match the installed .NET 8.0.425 SDK; change `<OrbitTargetFramework>` to `net10.0-windows` when building with the .NET 10 SDK, and the SDK version in `global.json` with it). `global.json` keeps every build, CI included, on the .NET 8 SDK: a newer SDK would compile with a newer C# version.

Run from the repository root:

```powershell
# 1. Build the entire solution
dotnet build OrbitFileManager.sln -c Release

# 2. Run the automated xUnit tests (isolated in temporary directories)
dotnet test OrbitFileManager.sln

# 3. UI checks with real windows, needs Git Bash (see tools/ui-harness/README.md)
& "$env:ProgramFiles\Git\bin\bash.exe" tools/ui-harness/runall.sh

# 4. Launch in development mode
dotnet run --project src/OrbitFileManager/OrbitFileManager.csproj

# 5. Publish the single self-contained OrbitFileManager.exe (what releases ship)
dotnet publish src/OrbitFileManager/OrbitFileManager.csproj `
  -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded `
  -o publish/OrbitFileManager
```

Every push to `main` and every pull request runs `.github/workflows/ci.yml` on GitHub: the solution and the UI harness build with warnings as errors, and the unit tests run, except those marked `[Trait("Category", "Timing")]` (wall-clock budgets that a shared build machine cannot hold).

Compression (`-p:EnableCompressionInSingleFile=true`) is deliberately off: it shrinks the exe from 155 to 69 MB, but the release zip is 63 MB either way, and it adds about 120 ms to every start and about 100 MB of memory.

---

## 3. Search Query Grammar

Orbit's search engine supports wildcards, field filters, size/date comparisons, regular expressions (protected by a 250 ms per-item match timeout), parentheses, and boolean operators (`AND`, `OR`, `NOT` — space between terms defaults to `AND`):

| Syntax | Description | Example |
|---|---|---|
| `*.ext` / `*term*` | Wildcard filename match (`*` and `?`) | `*.png`, `*.blend`, `sc_*_v??.exr` |
| `name:<pattern>` | Filename substring or wildcard match | `name:render`, `name:"final pass"` |
| `ext:<ext>` | Exact extension match (with or without `.`) | `ext:exr`, `ext:png OR ext:jpg` |
| `regex:<pattern>` | .NET regular expression against filename | `regex:^sc_[0-9]{2}_` |
| `size:<op><value>` | File size (`>`, `>=`, `<`, `<=`, `=`, `min..max`; `B/KB/MB/GB/TB`) | `size:>100MB`, `size:1MB..50MB` |
| `modified:<op><age/date>` | Relative age (`h`, `d`, `w`, `m`, `y`) or ISO date (`YYYY-MM-DD`) | `modified:<7d`, `modified:>2026-01-01` |
| `created:<op><age/date>` | Creation timestamp filter | `created:<24h` |
| `AND` / `OR` / `NOT` | Boolean logic & `( ... )` grouping | `name:character NOT name:backup` |

---

## 4. Default Keyboard Shortcuts

Shortcuts marked *(Customizable)* can be rebound in **Settings → Keyboard Shortcuts** (`Data/shortcuts.json`):

| Shortcut | Action |
|---|---|
| `Ctrl+T` | New Tab *(Customizable)* |
| `Ctrl+W` / Middle-Click Tab | Close Active Tab *(Customizable)* |
| `Ctrl+Shift+T` | Reopen Closed Tab *(Customizable)* |
| `Ctrl+Tab` / `Ctrl+Shift+Tab` | Next / Previous Tab (each tab keeps its own selection and scroll position) |
| `Alt+Left` / `Alt+Right` / `Alt+Up` | Back / Forward / Parent Folder (a folder that cannot open keeps its place in the history, so you can try again) |
| `Ctrl+L` / `Alt+D` | Edit Address Bar (a reload of the folder keeps what you are typing; switching tabs ends the edit) |
| `Ctrl+F` | Focus Quick Filter *(Customizable)*; the filter clears when another folder opens |
| `Ctrl+Shift+F` | Open Advanced Search Dialog *(Customizable)* |
| `Ctrl+Shift+D` | Toggle Dual-Pane Mode *(Customizable)* |
| `F6` | Switch Active Pane *(Customizable)* |
| `F2` / `Ctrl+M` | Rename Item / Batch Rename Tool *(Customizable)* |
| `Ctrl+Z` | Undo Last Batch Rename (one at a time; the status bar says when there is nothing to undo) |
| `Ctrl+C` / `Ctrl+X` / `Ctrl+V` | Copy / Cut / Paste (Windows Explorer compatible). A cut leaves the clipboard once its move is done; anything that could not move stays cut, so you can paste it again |
| Type a name / repeat its first character | Jump to a matching file or folder / cycle matches (all view modes) |
| `Ctrl+Shift+C` | Copy Full Path(s) |
| `Delete` / `Shift+Delete` | Recycle Bin / Permanent Delete |
| `Ctrl+Shift+N` / `Ctrl+N` | New Folder / New Empty Text File |
| `Ctrl+H` / `Ctrl+P` / `Ctrl+B` | Toggle Hidden Files / Preview Panel / Sidebar *(Customizable)* |
| `Ctrl+Shift+U` | Duplicate File Finder *(Customizable)* |
| `Ctrl+Shift+Z` | Folder Size Analyzer *(Customizable)* |
| `Ctrl+Shift+K` | File Checksum Calculator *(Customizable)* |
| `F5` / `Alt+Enter` | Refresh Workspace (the tabs on screen first, the others in the background) / Native Windows Properties |

Keys act on the active pane and on the control that has the keyboard focus. After a mouse click on a toolbar button the file-list keys still act on the list; a button or box reached with `Tab` or the arrow keys keeps `Enter`, `Delete` and `F2` for itself. A pane becomes active when you click in it, when its file list gets the keyboard focus or when its context menu opens, never by a key press alone. Holding a key down runs a command once (delete, paste, rename, a tool, `Enter` on a button), and a held `Enter` cannot answer the dialog it opened; moving around (`Backspace`, `Ctrl+Tab`, `Alt+Left`/`Right`/`Up`) repeats. A tool shortcut pressed again while that tool is still running shows a status message instead of starting it twice.

---

## 5. Manual Verification Checklist

Use a disposable test folder (never test destructive operations on production data):

1. **Large File Copy, Pause/Resume & Conflict Resolution**:
   - Open Dual-Pane mode (`Ctrl+Shift+D`), navigate Left and Right panes to two test folders, select a 1 GB+ file, and drag or copy (`Ctrl+C` / `Ctrl+V`) to the other pane.
   - Verify the expandable **Operation Queue** bar shows real-time MB/s speed, byte progress, and ETA. Click **Pause**, confirm disk transfer halts, then **Resume** or **Cancel** (verifying `.orbit_part` temporary files are cleaned up on cancel).
   - Paste again into the same folder to trigger the **Conflict Resolution Dialog** and test **Skip**, **Keep Both**, and **Overwrite**.
   - For local-to-NAS replacement, select a folder plus sibling MP4s and choose **Overwrite** with **Apply to all**. Verify the destination videos play the new content. Temporary replacement locks retry for up to 3 seconds; persistent locks show the affected path and error in the queue while preserving the old file.
2. **Moving Across Drives & USB/Removable Storage**:
   - Move a folder from `C:\TempTest` to a secondary/USB drive `D:\TempTest` and verify source removal occurs only after complete destination verification.
3. **Network Shares & Disconnection Handling**:
   - Enter a UNC path (`\\server\share`) in the Address Bar (`Ctrl+L`). Verify inaccessible or disconnected shares show a non-crashing inline error banner while keeping all tabs responsive.
   - Open tabs on a NAS share, then end Orbit from Task Manager and restart it with the NAS unplugged: the tabs come back marked unavailable, startup is not delayed, and **Retry** opens them once the NAS is back.
4. **Permission & Locked File Errors**:
   - Navigate into a restricted OS folder (e.g. `C:\System Volume Information`) or attempt to rename a file held open exclusively by another process; confirm Orbit logs the warning and displays a clean error message without crashing.
5. **External File Modifications (`FileSystemWatcher`)**:
   - While viewing a folder in Orbit, create or rename a file in that folder using PowerShell or Notepad; confirm Orbit automatically refreshes the tab within ~400 ms while preserving the selection, the scroll position, the preview and anything being typed in the address bar or the note box.
6. **Unicode & Long Paths**:
   - Create folders and files containing Thai, Japanese, emoji, and accented characters (`โปรเจกต์_テスト_🚀.txt`) nested >260 characters deep (enabled via `longPathAware` in `app.manifest`), then preview, batch-rename, and calculate SHA-256 checksums.
7. **High-Density Folders (10,000–100,000 Items)**:
   - Open a large directory in **Details** view; verify UI virtualization keeps scrolling smooth, `Ctrl+F` Quick Filter narrows items instantaneously, and switching to **Thumbnails** loads previews asynchronously in the background without freezing navigation.
   - In the sidebar's **Folder Tree**, expand `C:\Windows\WinSxS` (about 25,000 folders): it opens at once and scrolls smoothly to the end.
8. **Drag-and-Drop**:
   - Reorder tabs via drag-and-drop, drag folders onto the **Favorites** sidebar section to pin them, drag files between Left and Right panes (hold `Ctrl` to force Copy, `Shift` to force Move), and drag files between Orbit and Windows Explorer.
9. **Advanced Search**:
   - Search a large drive with `Ctrl+Shift+F`. While the tab's spinner turns, scroll the results, type in the Quick Filter, and delete a file in another tab: everything responds. **Stop search** (status bar, or the spinner on the tab) keeps the matches found so far; closing the tab stops the search at once.

---

## 6. Updates, Source Code & Releases

### Updating Orbit

Orbit checks this repository's [GitHub Releases](https://github.com/ariapiacere/orbit-file-manager/releases) a few seconds after it starts. When a newer version exists, an **Update to x.y.z** button appears at the right of the status bar. You can also use **Tools → Check for Updates...**.

The update window shows the release notes, downloads the zip, checks its SHA-256, closes Orbit, replaces `OrbitFileManager.exe` (under whatever name it was started) and starts Orbit again. `Data`, `Logs` and `Cache` are never touched. The new exe is copied next to the old one first and swapped in by a rename, retried for about 15 seconds if something holds the old exe, so a failed update leaves the old version working. The automatic check can be turned off in **Settings → Updates**.

Installs from 1.1.x and earlier are a folder of about 470 files. Their updater copies the new exe over the old one; on its first start the new exe removes the old files. It deletes only the exact names that 1.0.x–1.1.x shipped, and only in a folder that still holds `OrbitFileManager.dll`.

Orbit can only update itself when its exe is in a folder it can write to. A copy inside `Program Files` shows a link to the release page instead.

GitHub allows 60 API requests an hour per network without a token, shared by every PC behind the same public IP. Orbit therefore reads the latest version from the `releases/latest` page first and only calls the API when a newer version exists. If the API refuses, the update still installs from the release's download links; the update window then points to the release page for the notes.

### Getting the latest code

```powershell
git clone https://github.com/ariapiacere/orbit-file-manager.git
cd orbit-file-manager
git pull        # later: bring your copy up to date
```

### Releasing a new version

1. Bump `<Version>` in `Directory.Build.props` and commit.
2. Run `./tools/release.ps1 -Notes "What changed"` (needs the .NET 8 SDK and a logged-in GitHub CLI).

The script runs the tests, publishes the single-file exe (and stops if anything else lands next to it or its version is wrong), uploads `OrbitFileManager-win-x64-<version>.zip` (holding `OrbitFileManager\OrbitFileManager.exe`), its `.sha256` and the bare `OrbitFileManager.exe` as release `v<version>`, and pushes the tag. Every running copy offers the update on its next start. The newest exe is always at `https://github.com/ariapiacere/orbit-file-manager/releases/latest/download/OrbitFileManager.exe`.
