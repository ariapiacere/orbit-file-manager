using CommunityToolkit.Mvvm.ComponentModel;
using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using System.IO;

namespace OrbitFileManager.ViewModels;

/// <summary>What a commit of the note box wrote: the item, its note (null: removed) and whether the file was written.</summary>
public readonly record struct SavedNote(string ItemPath, string? Note, bool Written);

/// <summary>
/// The preview pane's note box. It belongs to one item at a time: text typed in it is saved to THAT item, never to
/// whatever is selected by then, when the box moves on to another item, on Save Note, when it loses the focus and on
/// exit. The same item listed again (a reload hands back a new FileEntryItem) leaves typed text, caret and focus alone.
/// </summary>
public sealed partial class ItemNoteEditor : ObservableObject
{
    private readonly MetadataStoreService _store;
    private string? _stored; // the item's note as the store holds it: loaded or last committed (trimmed; null = none)
    private bool _unwritten; // the last commit reached the store but not item_metadata.json (the write failed)

    /// <summary>The text in the box (two-way bound).</summary>
    [ObservableProperty]
    private string _text = string.Empty;

    /// <summary>The item whose note the box holds (normalized; null: none).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OwnerLabel))]
    private string? _itemPath;

    public ItemNoteEditor(MetadataStoreService store) => _store = store;

    /// <summary>Names the item the box writes to, shown above it.</summary>
    public string? OwnerLabel => ItemPath is null ? null : $"Note for {DisplayName(ItemPath)}";

    /// <summary>Text was typed that is not saved yet, or its write to the file failed and is still due.</summary>
    public bool IsDirty => ItemPath is { } path && (WriteStillDue(path) || !string.Equals(Clean(Text), _stored, StringComparison.Ordinal));

    /// <summary>
    /// The last commit's failed write has not reached item_metadata.json by other means: no later write of the file
    /// worked (a tag, a move, another note carry the store's memory there), and the store still holds the committed
    /// note for the item (a move with Replace onto it brought another note, which is the item's now).
    /// </summary>
    private bool WriteStillDue(string path) =>
        _unwritten && _store.HasUnsavedChanges
        && string.Equals(Clean(_store.GetMetadata(path)?.Note), _stored, StringComparison.Ordinal);

    /// <summary>
    /// Points the box at <paramref name="path"/> (null: no item). Moving to another item first saves the text typed
    /// for the one it leaves. The same item again keeps typed text, caret and focus; an untouched box shows the note
    /// the store holds for it by then (a move with Replace onto the item brought the moved file's note).
    /// </summary>
    /// <returns>What was saved for the item left, or null when nothing was.</returns>
    public SavedNote? ShowFor(string? path)
    {
        string? key = string.IsNullOrWhiteSpace(path) ? null : PathValidator.NormalizePath(path);
        if (key is not null && string.Equals(key, ItemPath, StringComparison.OrdinalIgnoreCase))
        {
            // Only a note that changed in the store replaces the text: an equal one leaves the box (and spaces typed
            // after the note) alone.
            if (!IsDirty)
            {
                _unwritten = false; // nothing of the box's own is due: a later write carried it, or a move replaced it
                string? current = Clean(_store.GetMetadata(key)?.Note);
                if (!string.Equals(current, _stored, StringComparison.Ordinal))
                {
                    _stored = current;
                    Text = current ?? string.Empty;
                }
            }
            return null;
        }

        SavedNote? saved = Commit();
        ItemPath = key;
        _stored = key is null ? null : Clean(_store.GetMetadata(key)?.Note);
        _unwritten = false;
        Text = _stored ?? string.Empty;
        return saved;
    }

    /// <summary>
    /// Saves typed text to the box's own item. An untouched box writes nothing. A write that failed leaves the box
    /// dirty until another write of the file carries the text there, so the next commit (Save Note, focus loss, exit,
    /// another item) tries again; the store's memory holds the text by then, so putting the old text back is a change
    /// and is written too.
    /// </summary>
    public SavedNote? Commit()
    {
        if (!IsDirty || ItemPath is not { } path)
            return null;

        string? note = Clean(Text);
        bool written = _store.SetNote(path, note);
        _stored = note; // SetNote changed the store's memory even when the file could not be written
        _unwritten = !written;
        return new SavedNote(path, note, written);
    }

    /// <summary>
    /// Save Note: <see cref="Commit"/>, and with nothing new typed, writes the file again if an earlier write failed (a
    /// note saved while the box was on another item is only in memory then). Null: nothing to write, the file is up to date.
    /// </summary>
    public SavedNote? Save()
    {
        if (Commit() is { } saved)
            return saved;
        if (ItemPath is not { } path || !_store.HasUnsavedChanges)
            return null;
        // The note the file now holds for the item, as written: the store's.
        return new SavedNote(path, Clean(_store.GetMetadata(path)?.Note), _store.Save());
    }

    /// <summary>
    /// Items were renamed or moved and their stored notes went with them (<see cref="MetadataStoreService.MovePaths"/>):
    /// the box follows its item the same way, the closest moved item at or above it deciding. Unsaved text stays
    /// unsaved; it is saved to the new place later.
    /// </summary>
    public void FollowMoves(IEnumerable<(string From, string To)> moves)
    {
        if (ItemPath is not { } path)
            return;

        var newPathFor = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (from, to) in moves)
        {
            string oldKey = PathValidator.NormalizePath(from);
            string newKey = PathValidator.NormalizePath(to);
            if (!string.IsNullOrEmpty(oldKey) && !string.IsNullOrEmpty(newKey))
                newPathFor[oldKey] = newKey;
        }

        for (string? probe = path; !string.IsNullOrEmpty(probe); probe = Path.GetDirectoryName(probe))
        {
            if (newPathFor.TryGetValue(probe, out string? newBase))
            {
                ItemPath = newBase + path[probe.Length..];
                return;
            }
        }
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string DisplayName(string path) => Path.GetFileName(path) is { Length: > 0 } name ? name : path;
}
