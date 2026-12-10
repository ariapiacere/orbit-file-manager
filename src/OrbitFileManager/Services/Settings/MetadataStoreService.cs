using OrbitFileManager.Models;
using OrbitFileManager.Utilities;
using System.IO;
using System.Text.Json;

namespace OrbitFileManager.Services.Settings;

public sealed class ItemUserMetadata
{
    public string? ColorTagHex { get; set; }
    public string? Note { get; set; }
}

/// <summary>
/// Color tags and notes, keyed by full path and saved to item_metadata.json. Every change saves the file once,
/// however many items it touches. Safe to call from any thread.
/// </summary>
public sealed class MetadataStoreService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly AppPathsService _paths;
    private readonly StructuredLogger _logger;
    private readonly object _gate = new();
    private readonly Dictionary<string, ItemUserMetadata> _entries = new(StringComparer.OrdinalIgnoreCase);
    private bool _unsaved; // _gate

    public string MetadataFilePath => Path.Combine(_paths.DataDirectory, "item_metadata.json");

    /// <summary>How many times the file was written; lets tests check that a change saves once.</summary>
    public int SaveCount { get; private set; }

    public MetadataStoreService(AppPathsService paths, StructuredLogger logger)
    {
        _paths = paths;
        _logger = logger;
        Load();
    }

    public void Load()
    {
        try
        {
            if (File.Exists(MetadataFilePath))
            {
                string json = File.ReadAllText(MetadataFilePath);
                var data = JsonSerializer.Deserialize<Dictionary<string, ItemUserMetadata>>(json, JsonOptions);
                lock (_gate)
                {
                    _entries.Clear();
                    _unsaved = false; // what is held now is what the file holds
                    if (data is not null)
                    {
                        foreach (var kvp in data)
                            _entries[PathValidator.NormalizePath(kvp.Key)] = kvp.Value;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("Metadata", "Unable to load item_metadata.json.", ex);
        }
    }

    /// <returns>False when the file could not be written (logged).</returns>
    public bool Save()
    {
        lock (_gate)
            return SaveLocked();
    }

    /// <summary>The last write of the file failed: it lacks changes held here (they go with the next write that works).</summary>
    public bool HasUnsavedChanges
    {
        get
        {
            lock (_gate)
                return _unsaved;
        }
    }

    /// <returns>False when the file could not be written (logged); the change is still kept in memory.</returns>
    private bool SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(_paths.DataDirectory);
            string temp = MetadataFilePath + ".tmp";
            string json = JsonSerializer.Serialize(_entries, JsonOptions);
            File.WriteAllText(temp, json);
            File.Move(temp, MetadataFilePath, overwrite: true);
            SaveCount++;
            _unsaved = false;
            return true;
        }
        catch (Exception ex)
        {
            _logger.Error("Metadata", "Unable to save item_metadata.json.", ex);
            _unsaved = true;
            return false;
        }
    }

    public ItemUserMetadata? GetMetadata(string fullPath)
    {
        string key = PathValidator.NormalizePath(fullPath);
        lock (_gate)
            return _entries.TryGetValue(key, out var meta) ? meta : null;
    }

    public void SetColorTag(string fullPath, string? colorHex) => SetColorTags([fullPath], colorHex);

    /// <summary>Gives every item the same color tag (null clears it), then saves once. Returns how many changed.</summary>
    public int SetColorTags(IEnumerable<string> fullPaths, string? colorHex)
    {
        string? hex = string.IsNullOrWhiteSpace(colorHex) ? null : colorHex;
        int changed = 0;
        lock (_gate)
        {
            foreach (string path in fullPaths)
            {
                string key = PathValidator.NormalizePath(path);
                if (string.IsNullOrEmpty(key))
                    continue;

                if (!_entries.TryGetValue(key, out var meta))
                {
                    if (hex is null)
                        continue;
                    meta = new ItemUserMetadata();
                    _entries[key] = meta;
                }

                if (string.Equals(meta.ColorTagHex, hex, StringComparison.OrdinalIgnoreCase))
                    continue;

                meta.ColorTagHex = hex;
                CleanupIfEmpty(key, meta);
                changed++;
            }

            if (changed > 0)
                SaveLocked();
        }
        return changed;
    }

    /// <returns>False when item_metadata.json could not be written (the note is kept in memory and saved with the next change).</returns>
    public bool SetNote(string fullPath, string? note)
    {
        string key = PathValidator.NormalizePath(fullPath);
        if (string.IsNullOrEmpty(key))
            return true;

        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var meta))
            {
                // No note to remove here, but a removal whose write failed is only in memory: the file still holds
                // the old note, so write it now.
                if (string.IsNullOrWhiteSpace(note))
                    return !_unsaved || SaveLocked();
                meta = new ItemUserMetadata();
                _entries[key] = meta;
            }

            meta.Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            CleanupIfEmpty(key, meta);
            return SaveLocked();
        }
    }

    /// <summary>
    /// Carries tags and notes along with items that were renamed or moved: each item's own entry and, for a folder,
    /// the entries of everything inside it. All moves apply at once, so swapping two names swaps their tags. An
    /// entry already at the new path is replaced. Saves once; returns how many entries moved.
    /// </summary>
    public int MovePaths(IEnumerable<(string From, string To)> moves)
    {
        var newPathFor = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (from, to) in moves)
        {
            string oldKey = PathValidator.NormalizePath(from);
            string newKey = PathValidator.NormalizePath(to);
            if (!string.IsNullOrEmpty(oldKey) && !string.IsNullOrEmpty(newKey) && !string.Equals(oldKey, newKey, StringComparison.Ordinal))
                newPathFor[oldKey] = newKey;
        }

        if (newPathFor.Count == 0)
            return 0;

        lock (_gate)
        {
            if (_entries.Count == 0)
                return 0;

            var moved = new List<(string Key, ItemUserMetadata Meta)>();
            foreach (string key in _entries.Keys.ToList())
            {
                // The closest moved item at or above this entry decides where it goes.
                for (string? probe = key; !string.IsNullOrEmpty(probe); probe = Path.GetDirectoryName(probe))
                {
                    if (newPathFor.TryGetValue(probe, out string? newBase))
                    {
                        moved.Add((newBase + key[probe.Length..], _entries[key]));
                        _entries.Remove(key);
                        break;
                    }
                }
            }

            foreach (var (key, meta) in moved)
                _entries[key] = meta;

            if (moved.Count > 0)
                SaveLocked();
            return moved.Count;
        }
    }

    public void DecorateItems(IEnumerable<FileEntryItem> items)
    {
        lock (_gate)
        {
            if (_entries.Count == 0)
                return;

            foreach (var item in items)
            {
                if (_entries.TryGetValue(PathValidator.NormalizePath(item.FullPath), out var meta))
                {
                    item.ColorTagHex = meta.ColorTagHex;
                    item.Note = meta.Note;
                }
            }
        }
    }

    private void CleanupIfEmpty(string key, ItemUserMetadata meta)
    {
        if (string.IsNullOrWhiteSpace(meta.ColorTagHex) && string.IsNullOrWhiteSpace(meta.Note))
            _entries.Remove(key);
    }
}
