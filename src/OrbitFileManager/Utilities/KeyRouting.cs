using System.Windows.Input;

namespace OrbitFileManager.Utilities;

/// <summary>Where keyboard focus is when a key is pressed in the main window.</summary>
public enum KeyScope
{
    /// <summary>A file list or anything inside one (a row, a cell).</summary>
    FileList,

    /// <summary>The folder tree.</summary>
    Tree,

    /// <summary>A text box (address bar, quick filter, note box).</summary>
    Text,

    /// <summary>A menu or other popup.</summary>
    Popup,

    /// <summary>A button, tab, sidebar entry and so on that got focus from a mouse click, a dialog or code, or no focus at all.</summary>
    Clicked,

    /// <summary>A button, menu item, tab or sidebar entry the user moved to with Tab or the arrow keys.</summary>
    TabbedTo
}

/// <summary>What the main window does with a file-list key.</summary>
public enum KeyAction
{
    /// <summary>Not the window's key: the focused control gets it.</summary>
    PassThrough,

    /// <summary>Marked handled and nothing done (a held key does its action once).</summary>
    Swallow,

    OpenSelected,
    OpenTreeFolder,
    Delete,
    DeletePermanently,
    Rename,
    NavigateUp,
    Copy,
    Cut,
    Paste,
    SelectAll,
    UndoBatchRename
}

/// <summary>
/// Which control a file-list key belongs to. After a mouse click on a button, a tab or a sidebar entry the keys still act
/// on the file list (the click leaves focus there; Enter must not click the button again). A control reached with Tab
/// or the arrow keys gets Enter; keys that act on the selected items (Delete, F2, Ctrl+C, Ctrl+X) do nothing there. The
/// folder tree opens its own highlighted folder with Enter and never deletes, renames or copies the list's items. Menus
/// and text boxes keep every key. A held key does its action once, also on a control reached with Tab; Backspace keeps
/// going up.
/// </summary>
public static class KeyRouting
{
    public static KeyAction ForListKey(KeyScope scope, ModifierKeys modifiers, Key key, bool isRepeat)
    {
        KeyAction action = (modifiers, key) switch
        {
            (ModifierKeys.None, Key.Enter) => scope == KeyScope.Tree ? KeyAction.OpenTreeFolder : KeyAction.OpenSelected,
            (ModifierKeys.None, Key.Delete) => KeyAction.Delete,
            (ModifierKeys.Shift, Key.Delete) => KeyAction.DeletePermanently,
            (ModifierKeys.None, Key.F2) => KeyAction.Rename,
            (ModifierKeys.None, Key.Back) => KeyAction.NavigateUp,
            (ModifierKeys.Control, Key.C) => KeyAction.Copy,
            (ModifierKeys.Control, Key.X) => KeyAction.Cut,
            (ModifierKeys.Control, Key.V) => KeyAction.Paste,
            (ModifierKeys.Control, Key.A) => KeyAction.SelectAll,
            (ModifierKeys.Control, Key.Z) => KeyAction.UndoBatchRename,
            _ => KeyAction.PassThrough
        };
        if (action == KeyAction.PassThrough)
            return action;

        // Keys about the folder on screen rather than the selected items.
        bool folderKey = action is KeyAction.NavigateUp or KeyAction.Paste or KeyAction.SelectAll or KeyAction.UndoBatchRename;
        bool allowed = scope switch
        {
            KeyScope.FileList or KeyScope.Clicked => true,
            KeyScope.Tree => folderKey || action == KeyAction.OpenTreeFolder,
            KeyScope.TabbedTo => folderKey,
            _ => false // text boxes and menus
        };
        if (!allowed)
        {
            // A control reached with Tab gets the key once while it is held: a button clicks on every Enter it gets, so a
            // held Enter on toolbar Paste would paste again and again.
            return isRepeat && scope == KeyScope.TabbedTo ? KeyAction.Swallow : KeyAction.PassThrough;
        }

        return isRepeat && action != KeyAction.NavigateUp ? KeyAction.Swallow : action;
    }

    /// <summary>
    /// A dialog's PreviewKeyDown: an auto-repeated Enter does nothing. Enter held on a toolbar button that asks first
    /// (Delete, Paste into a name clash, New Folder) goes on repeating into the dialog it opened, and must not press
    /// its default button; a new press of Enter still does.
    /// </summary>
    public static void IgnoreHeldEnter(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat && e.Key == Key.Enter)
            e.Handled = true;
    }
}
