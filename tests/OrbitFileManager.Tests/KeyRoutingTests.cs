using OrbitFileManager.Utilities;
using System.Windows.Input;
using Xunit;

namespace OrbitFileManager.Tests;

public sealed class KeyRoutingTests
{
    [Theory]
    // In the file list, and after a mouse click left focus on a button or tab: every key acts on the list (as before).
    [InlineData(KeyScope.FileList, ModifierKeys.None, Key.Enter, false, KeyAction.OpenSelected)]
    [InlineData(KeyScope.Clicked, ModifierKeys.None, Key.Enter, false, KeyAction.OpenSelected)]
    [InlineData(KeyScope.Clicked, ModifierKeys.None, Key.Delete, false, KeyAction.Delete)]
    [InlineData(KeyScope.Clicked, ModifierKeys.None, Key.F2, false, KeyAction.Rename)]
    [InlineData(KeyScope.Clicked, ModifierKeys.Control, Key.V, false, KeyAction.Paste)]
    [InlineData(KeyScope.Clicked, ModifierKeys.Control, Key.Z, false, KeyAction.UndoBatchRename)]
    [InlineData(KeyScope.FileList, ModifierKeys.Shift, Key.Delete, false, KeyAction.DeletePermanently)]
    [InlineData(KeyScope.FileList, ModifierKeys.Control, Key.C, false, KeyAction.Copy)]
    [InlineData(KeyScope.FileList, ModifierKeys.Control, Key.X, false, KeyAction.Cut)]
    [InlineData(KeyScope.FileList, ModifierKeys.Control, Key.A, false, KeyAction.SelectAll)]
    [InlineData(KeyScope.FileList, ModifierKeys.None, Key.Back, false, KeyAction.NavigateUp)]
    // A button, tab or menu item reached with Tab or the arrow keys gets Enter; the selection keys do nothing there.
    [InlineData(KeyScope.TabbedTo, ModifierKeys.None, Key.Enter, false, KeyAction.PassThrough)]
    [InlineData(KeyScope.TabbedTo, ModifierKeys.None, Key.Delete, false, KeyAction.PassThrough)]
    [InlineData(KeyScope.TabbedTo, ModifierKeys.None, Key.F2, false, KeyAction.PassThrough)]
    [InlineData(KeyScope.TabbedTo, ModifierKeys.Control, Key.C, false, KeyAction.PassThrough)]
    [InlineData(KeyScope.TabbedTo, ModifierKeys.Control, Key.V, false, KeyAction.Paste)]
    [InlineData(KeyScope.TabbedTo, ModifierKeys.None, Key.Back, false, KeyAction.NavigateUp)]
    // The folder tree opens its own folder with Enter and never deletes, renames or copies the list's items.
    [InlineData(KeyScope.Tree, ModifierKeys.None, Key.Enter, false, KeyAction.OpenTreeFolder)]
    [InlineData(KeyScope.Tree, ModifierKeys.None, Key.Delete, false, KeyAction.PassThrough)]
    [InlineData(KeyScope.Tree, ModifierKeys.Shift, Key.Delete, false, KeyAction.PassThrough)]
    [InlineData(KeyScope.Tree, ModifierKeys.None, Key.F2, false, KeyAction.PassThrough)]
    [InlineData(KeyScope.Tree, ModifierKeys.Control, Key.C, false, KeyAction.PassThrough)]
    [InlineData(KeyScope.Tree, ModifierKeys.Control, Key.X, false, KeyAction.PassThrough)]
    [InlineData(KeyScope.Tree, ModifierKeys.Control, Key.V, false, KeyAction.Paste)]
    [InlineData(KeyScope.Tree, ModifierKeys.Control, Key.A, false, KeyAction.SelectAll)]
    [InlineData(KeyScope.Tree, ModifierKeys.Control, Key.Z, false, KeyAction.UndoBatchRename)]
    [InlineData(KeyScope.Tree, ModifierKeys.None, Key.Back, false, KeyAction.NavigateUp)]
    // Menus and text boxes keep every key.
    [InlineData(KeyScope.Popup, ModifierKeys.None, Key.Enter, false, KeyAction.PassThrough)]
    [InlineData(KeyScope.Popup, ModifierKeys.Control, Key.V, false, KeyAction.PassThrough)]
    [InlineData(KeyScope.Text, ModifierKeys.None, Key.Delete, false, KeyAction.PassThrough)]
    [InlineData(KeyScope.Text, ModifierKeys.Control, Key.A, false, KeyAction.PassThrough)]
    // A held key does its action once; Backspace keeps going up.
    [InlineData(KeyScope.FileList, ModifierKeys.Control, Key.V, true, KeyAction.Swallow)]
    [InlineData(KeyScope.FileList, ModifierKeys.None, Key.Enter, true, KeyAction.Swallow)]
    [InlineData(KeyScope.FileList, ModifierKeys.None, Key.Delete, true, KeyAction.Swallow)]
    [InlineData(KeyScope.Clicked, ModifierKeys.Control, Key.Z, true, KeyAction.Swallow)]
    [InlineData(KeyScope.Tree, ModifierKeys.None, Key.Enter, true, KeyAction.Swallow)]
    [InlineData(KeyScope.FileList, ModifierKeys.None, Key.Back, true, KeyAction.NavigateUp)]
    [InlineData(KeyScope.TabbedTo, ModifierKeys.None, Key.Back, true, KeyAction.NavigateUp)]
    // A button reached with Tab clicks once while Enter is held (toolbar Paste pasted on every repeat); text boxes, menus
    // and the tree still get every repeat of the keys they keep.
    [InlineData(KeyScope.TabbedTo, ModifierKeys.None, Key.Enter, true, KeyAction.Swallow)]
    [InlineData(KeyScope.TabbedTo, ModifierKeys.None, Key.Delete, true, KeyAction.Swallow)]
    [InlineData(KeyScope.Text, ModifierKeys.None, Key.Enter, true, KeyAction.PassThrough)]
    [InlineData(KeyScope.Text, ModifierKeys.None, Key.Delete, true, KeyAction.PassThrough)]
    [InlineData(KeyScope.Popup, ModifierKeys.None, Key.Enter, true, KeyAction.PassThrough)]
    [InlineData(KeyScope.Tree, ModifierKeys.None, Key.Delete, true, KeyAction.PassThrough)]
    // Not a list key at all.
    [InlineData(KeyScope.FileList, ModifierKeys.None, Key.Down, false, KeyAction.PassThrough)]
    [InlineData(KeyScope.FileList, ModifierKeys.Control | ModifierKeys.Shift, Key.V, false, KeyAction.PassThrough)]
    public void ListKeys_FollowTheFocusedControl(KeyScope scope, ModifierKeys modifiers, Key key, bool isRepeat, KeyAction expected)
    {
        Assert.Equal(expected, KeyRouting.ForListKey(scope, modifiers, key, isRepeat));
    }
}
