using OrbitFileManager.Services.Settings;
using OrbitFileManager.ViewModels;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>
/// The preview pane's note box: text typed in it is never lost (a reload, another item, a rename) and never written to
/// a different item than the one it was typed for.
/// </summary>
public sealed class ItemNoteEditorTests : IDisposable
{
    private const string A = @"D:\shots\a.exr";
    private const string B = @"D:\shots\b.exr";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"OrbitNoteTests_{Guid.NewGuid():N}");
    private readonly AppPathsService _paths;
    private readonly MetadataStoreService _store;

    public ItemNoteEditorTests()
    {
        Directory.CreateDirectory(_root);
        _paths = new AppPathsService(Path.Combine(_root, "app"));
        _store = new MetadataStoreService(_paths, new StructuredLogger(_paths));
    }

    private string? Stored(string path) => _store.GetMetadata(path)?.Note;

    /// <summary>The note as item_metadata.json holds it (not the store's memory).</summary>
    private string? OnDisk(string path) => new MetadataStoreService(_paths, new StructuredLogger(_paths)).GetMetadata(path)?.Note;

    /// <summary>Another program holds item_metadata.json (a backup, an antivirus scan): it cannot be replaced.</summary>
    private FileStream LockMetadataFile() => new(_store.MetadataFilePath, FileMode.Open, FileAccess.Read, FileShare.None);

    // A reload lists the same file again as a new item (the selection reports it again): what is being typed stays,
    // and nothing is written.
    [Fact]
    public void SameItemListedAgain_KeepsTheTypedText()
    {
        _store.SetNote(A, "old");
        var box = new ItemNoteEditor(_store);
        box.ShowFor(A);
        box.Text = "old + draft";
        int saves = _store.SaveCount;

        Assert.Null(box.ShowFor(@"d:\SHOTS\a.exr"));

        Assert.Equal("old + draft", box.Text);
        Assert.Equal(saves, _store.SaveCount);
        Assert.Equal("old", Stored(A));
    }

    // Another item selected: the text is saved to the item it was typed for, not to the item selected now.
    [Fact]
    public void MovingToAnotherItem_SavesToTheItemItWasTypedFor()
    {
        var box = new ItemNoteEditor(_store);
        box.ShowFor(A);
        box.Text = "for a";

        var saved = box.ShowFor(B);

        Assert.Equal(new SavedNote(A, "for a", true), saved);
        Assert.Equal("for a", Stored(A));
        Assert.Null(Stored(B));
        Assert.Equal(string.Empty, box.Text);
        Assert.Equal(B, box.ItemPath);
        Assert.Equal("Note for b.exr", box.OwnerLabel);

        box.ShowFor(A);
        Assert.Equal("for a", box.Text);
    }

    [Fact]
    public void UntouchedNote_WritesNothing()
    {
        _store.SetNote(A, "old");
        int saves = _store.SaveCount;
        var box = new ItemNoteEditor(_store);

        box.ShowFor(A);
        box.Text = "old  "; // only spaces added: the note is the same
        box.ShowFor(B);
        box.ShowFor(null);

        Assert.Equal(saves, _store.SaveCount);
        Assert.Equal("old", Stored(A));
        Assert.Null(box.ItemPath);
        Assert.Null(box.OwnerLabel);
    }

    [Fact]
    public void EmptiedText_RemovesTheNote()
    {
        _store.SetNote(A, "old");
        var box = new ItemNoteEditor(_store);
        box.ShowFor(A);
        box.Text = "   ";

        box.ShowFor(B);

        Assert.Null(_store.GetMetadata(A));
    }

    // Save Note, focus loss and exit save to the box's item; a second commit with nothing new writes nothing.
    [Fact]
    public void Commit_SavesOnceToTheBoxesOwnItem()
    {
        var box = new ItemNoteEditor(_store);
        box.ShowFor(A);
        box.Text = "  approved  ";

        Assert.Equal(new SavedNote(A, "approved", true), box.Commit());
        int saves = _store.SaveCount;
        Assert.Null(box.Commit());

        Assert.Equal("approved", Stored(A));
        Assert.Equal(saves, _store.SaveCount);
        Assert.False(box.IsDirty);
    }

    // item_metadata.json could not be written: the box marked the text saved anyway, so the Save Note click (its focus
    // loss commits first) reported "Saved note", and neither Save Note, the focus loss nor exit wrote it again.
    [Fact]
    public void FailedWrite_LeavesTheTextUnsaved_AndSaveNoteWritesItOnceItCan()
    {
        _store.SetNote(B, "b"); // the file exists
        var box = new ItemNoteEditor(_store);
        box.ShowFor(A);
        box.Text = "typed";

        using (LockMetadataFile())
        {
            Assert.Equal(new SavedNote(A, "typed", false), box.Commit()); // the focus loss
            Assert.True(box.IsDirty);
            Assert.Equal(new SavedNote(A, "typed", false), box.Save()); // the click: tried again, not "saved"
        }
        Assert.Equal(new SavedNote(A, "typed", true), box.Save());
        Assert.False(box.IsDirty);
        Assert.Equal("typed", OnDisk(A));

        // A failed write as the box moved to another item: back on A the box shows the note (from memory) and is
        // clean, but Save Note still writes the file.
        box.Text = "typed 2";
        using (LockMetadataFile())
            Assert.Equal(new SavedNote(A, "typed 2", false), box.ShowFor(B));
        box.ShowFor(A);
        Assert.False(box.IsDirty);
        Assert.Equal("typed", OnDisk(A));
        Assert.Equal(new SavedNote(A, "typed 2", true), box.Save());
        Assert.Equal("typed 2", OnDisk(A));
        Assert.Null(box.Save()); // nothing left to write
    }

    // A failed write still changed the store's memory, but the box kept the old note as its baseline: putting the old
    // text back counted as untouched, so nothing undid the rejected text, and Save Note wrote it to disk while it
    // reported the old note as saved. The same for a note cleared again that was empty before.
    [Fact]
    public void FailedWrite_ThenTheOldTextPutBack_SavesTheOldText()
    {
        _store.SetNote(A, "old");
        var box = new ItemNoteEditor(_store);
        box.ShowFor(A);
        box.Text = "old - rejected";

        using (LockMetadataFile())
            Assert.Equal(new SavedNote(A, "old - rejected", false), box.Commit()); // the focus loss
        box.Text = "old"; // the user changes their mind

        Assert.Equal(new SavedNote(A, "old", true), box.Save());
        Assert.Equal("old", OnDisk(A));
        Assert.Equal("old", Stored(A));
        Assert.False(box.IsDirty);

        box.ShowFor(B);
        box.Text = "typed";
        using (LockMetadataFile())
            Assert.Equal(new SavedNote(B, "typed", false), box.Commit());
        box.Text = "";

        Assert.Equal(new SavedNote(B, null, true), box.Commit()); // the next focus loss
        Assert.Null(Stored(B));
        Assert.Null(OnDisk(B));
        Assert.Null(box.Save());
    }

    // A note cleared while the file was held (an item with no colour tag): the store's memory dropped the item's
    // entry, so the retry found nothing to remove and reported it written without writing the file. Save Note, the
    // next item and exit said "Saved" while item_metadata.json still held the old note, and it came back next start.
    [Fact]
    public void FailedRemoval_IsTriedAgain_AndSavedOnlyOnceTheFileHoldsIt()
    {
        _store.SetNote(A, "old");
        var box = new ItemNoteEditor(_store);
        box.ShowFor(A);
        box.Text = "";

        using (LockMetadataFile())
        {
            Assert.Equal(new SavedNote(A, null, false), box.Commit()); // the focus loss
            Assert.Null(_store.GetMetadata(A));
            Assert.True(box.IsDirty);
            Assert.Equal(new SavedNote(A, null, false), box.Commit()); // the next focus loss: still not written
            Assert.Equal(new SavedNote(A, null, false), box.Save()); // the click: tried again, not "saved"
            Assert.True(box.IsDirty);
        }
        Assert.Equal("old", OnDisk(A));

        Assert.Equal(new SavedNote(A, null, true), box.Save());
        Assert.Null(OnDisk(A));
        Assert.False(box.IsDirty);
        Assert.Null(box.Save()); // nothing left to write

        // The same when the box moves on to another item (or the app exits) after the failed removal.
        _store.SetNote(A, "old");
        box.ShowFor(B);
        box.ShowFor(A);
        box.Text = " ";
        using (LockMetadataFile())
            Assert.Equal(new SavedNote(A, null, false), box.Commit());
        Assert.Equal(new SavedNote(A, null, true), box.ShowFor(B));
        Assert.Null(OnDisk(A));
    }

    // A file moved onto the item in the box (a paste with Replace): the store's entry for the item is the moved file's
    // now, but the box kept the replaced file's note, and an edit of it was written over the note that moved in. An
    // untouched box shows the store's note when the item is listed again; one whose note did not change keeps its text.
    [Fact]
    public void ItemReplacedByAMove_UntouchedBoxShowsTheNoteThatMovedIn()
    {
        const string source = @"D:\in\a.exr";
        _store.SetNote(source, "needs fix");
        _store.SetNote(A, "approved v1");
        var box = new ItemNoteEditor(_store);
        box.ShowFor(A);
        box.Text = "approved v1 "; // a space typed after the note: still the same note
        Assert.Null(box.ShowFor(A)); // a reload
        Assert.Equal("approved v1 ", box.Text);

        (string, string)[] moves = [(source, A)];
        _store.MovePaths(moves);
        box.FollowMoves(moves);
        Assert.Null(box.ShowFor(A)); // the reload after the move selects the item again

        Assert.Equal("needs fix", box.Text);
        Assert.False(box.IsDirty);
        box.Text = "needs fix - checked";
        box.ShowFor(B);
        Assert.Equal("needs fix - checked", Stored(A));
    }

    // A failed write kept the box dirty after another save (here the move's own) had written the note to the file: the
    // box was not re-read when the item was listed again, kept the replaced file's note, and the next commit wrote it
    // over the note that moved in, reporting "Saved note". A box whose text reached the file is clean again.
    [Fact]
    public void FailedWrite_ThenItemReplacedByAMove_BoxShowsTheNoteThatMovedIn()
    {
        const string source = @"D:\in\a.exr";
        _store.SetNote(source, "needs fix");
        _store.SetNote(A, "approved");
        var box = new ItemNoteEditor(_store);
        box.ShowFor(A);
        box.Text = "approved - x";
        using (LockMetadataFile())
            Assert.Equal(new SavedNote(A, "approved - x", false), box.Commit()); // the focus loss

        (string, string)[] moves = [(source, A)];
        _store.MovePaths(moves); // a paste with Replace: written, with the box's note in it before the move replaced it
        box.FollowMoves(moves);
        Assert.Null(box.ShowFor(A)); // the reload after the move selects the item again

        Assert.Equal("needs fix", box.Text);
        Assert.False(box.IsDirty);
        int saves = _store.SaveCount;
        Assert.Null(box.ShowFor(B));
        Assert.Equal(saves, _store.SaveCount);
        Assert.Equal("needs fix", OnDisk(A));
    }

    // The same while the file is still held when the move lands: the move's entry is the item's note now, though it is
    // only in memory; the box's failed write is not due any more and must not be retried over it.
    [Fact]
    public void FailedWrite_ThenItemReplacedByAMoveThatCannotBeWrittenEither_BoxShowsTheNoteThatMovedIn()
    {
        const string source = @"D:\in\a.exr";
        _store.SetNote(source, "needs fix");
        _store.SetNote(A, "approved");
        var box = new ItemNoteEditor(_store);
        box.ShowFor(A);
        box.Text = "approved - x";
        (string, string)[] moves = [(source, A)];
        using (LockMetadataFile())
        {
            Assert.Equal(new SavedNote(A, "approved - x", false), box.Commit());
            _store.MovePaths(moves);
            box.FollowMoves(moves);
            Assert.Null(box.ShowFor(A));

            Assert.Equal("needs fix", box.Text);
            Assert.False(box.IsDirty);
            Assert.Null(box.Commit()); // the next focus loss
        }
        Assert.Null(box.ShowFor(B));
        Assert.Equal("needs fix", Stored(A));
        Assert.True(_store.Save()); // the file catches up (Save Note, the next change)
        Assert.Equal("needs fix", OnDisk(A));
    }

    // Another save wrote the file after a failed commit: the box is clean, and moving on writes nothing again.
    [Fact]
    public void FailedWrite_ThenTheFileWrittenByAnotherSave_WritesNothingMore()
    {
        var box = new ItemNoteEditor(_store);
        box.ShowFor(A);
        box.Text = "typed";
        _store.SetNote(B, "b"); // the file exists
        using (LockMetadataFile())
            Assert.Equal(new SavedNote(A, "typed", false), box.Commit());
        Assert.True(box.IsDirty);

        _store.SetColorTag(B, "#FF0000"); // a colour tag saved from the list: the file holds the note now
        Assert.Equal("typed", OnDisk(A));
        Assert.False(box.IsDirty);
        int saves = _store.SaveCount;
        Assert.Null(box.Commit());
        Assert.Null(box.ShowFor(B));
        Assert.Equal(saves, _store.SaveCount);
    }

    // A rename while text is typed but not saved: the stored note moves with the file (MovePaths) and the box follows,
    // so the text is saved under the new name, not left on the old one.
    [Fact]
    public void RenamedItem_TakesItsTypedNoteAlong()
    {
        const string renamed = @"D:\shots\a_final.exr";
        var box = new ItemNoteEditor(_store);
        box.ShowFor(A);
        box.Text = "typed";

        (string, string)[] moves = [(A, renamed)];
        _store.MovePaths(moves);
        box.FollowMoves(moves);

        Assert.Null(box.ShowFor(renamed)); // the renamed file selected again: same item
        Assert.Equal("typed", box.Text);
        box.ShowFor(null);
        Assert.Equal("typed", Stored(renamed));
        Assert.Null(_store.GetMetadata(A));
    }

    // A folder above the item moved: the box follows as the stored notes do, the closest moved folder deciding, also
    // when the move is spelled with another case or a trailing separator.
    [Fact]
    public void MovedFolder_ItemInsideFollows()
    {
        var box = new ItemNoteEditor(_store);
        box.ShowFor(@"D:\s\scene\comp\v.nk");

        box.FollowMoves([(@"d:\S\", @"D:\elsewhere"), (@"D:\s\SCENE\", @"D:\d\scene")]);

        Assert.Equal(@"D:\d\scene\comp\v.nk", box.ItemPath);

        box.FollowMoves([(@"D:\other", @"D:\other2")]);
        Assert.Equal(@"D:\d\scene\comp\v.nk", box.ItemPath);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch { }
    }
}
