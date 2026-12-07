using OrbitFileManager.Models;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace OrbitFileManager.Services.Thumbnails;

public sealed class ThumbnailService
{
    private const int MaxCacheEntries = 512;
    private readonly ConcurrentDictionary<string, BitmapSource?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _concurrencyGate = new(MaxParallelThumbnails, MaxParallelThumbnails);
    private int _cacheGeneration;

    private static readonly HashSet<string> SupportedThumbnailExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tiff", ".tif", ".ico",
        ".mp4", ".mov", ".mkv", ".avi", ".wmv", ".webm", ".pdf"
    };

    /// <summary>
    /// Makes thumbnails for <paramref name="items"/>, in list order, up to <see cref="MaxParallelThumbnails"/> at a
    /// time (one at a time took 6.4 s for 400 photos). Finished ones are handed to the UI at background priority, so
    /// clicks and keys stay ahead of them.
    /// </summary>
    public async Task PopulateThumbnailsForTabAsync(IReadOnlyList<FileEntryItem> items, CancellationToken cancellationToken)
    {
        var wanted = items
            .Where(item => !item.IsDirectory && item.Thumbnail is null && SupportedThumbnailExtensions.Contains(item.Extension))
            .ToList();
        if (wanted.Count == 0)
            return;

        var options = new ParallelOptions { MaxDegreeOfParallelism = MaxParallelThumbnails, CancellationToken = cancellationToken };
        try
        {
            await Parallel.ForEachAsync(wanted, options, async (item, token) =>
            {
                await _concurrencyGate.WaitAsync(token);
                BitmapSource? bmp;
                try
                {
                    bmp = GetOrCreateThumbnail(item.FullPath, 128);
                }
                finally
                {
                    _concurrencyGate.Release();
                }

                if (bmp is null || token.IsCancellationRequested)
                    return;

                if (Application.Current?.Dispatcher is { } disp)
                    await disp.InvokeAsync(() => item.Thumbnail = bmp, System.Windows.Threading.DispatcherPriority.Background, token);
                else
                    item.Thumbnail = bmp;
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Thumbnails made at once, across all tabs (shell extractors and disks don't gain from more).</summary>
    public const int MaxParallelThumbnails = 4;

    public BitmapSource? GetOrCreateThumbnail(string fullPath, int pixelSize = 128)
    {
        int generation = Volatile.Read(ref _cacheGeneration);
        string key;
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
                return null;
            key = $"{generation}|{pixelSize}|{fullPath}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        if (_cache.TryGetValue(key, out var cached))
            return cached;

        if (_cache.Count > MaxCacheEntries)
            _cache.Clear();

        BitmapSource? generated = TryExtractShellImage(fullPath, pixelSize) ?? TryDecodeWicThumbnail(fullPath, pixelSize);
        _cache[key] = generated;
        return generated;
    }

    public void ClearCache()
    {
        // In-flight loads from before a replacement must not repopulate the current cache.
        Interlocked.Increment(ref _cacheGeneration);
        _cache.Clear();
    }

    public static BitmapSource? TryExtractShellImage(string fullPath, int size, bool thumbnailOnly = true)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            return null;

        Guid iid = new("bcc18b79-ba16-442f-80c4-8a59c30c463b"); // IShellItemImageFactory
        IntPtr factoryPtr = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IShellItemImageFactory? factory = null;

        try
        {
            int hr = SHCreateItemFromParsingName(fullPath, IntPtr.Zero, ref iid, out factoryPtr);
            if (hr != 0 || factoryPtr == IntPtr.Zero)
                return null;

            factory = (IShellItemImageFactory)Marshal.GetTypedObjectForIUnknown(factoryPtr, typeof(IShellItemImageFactory));
            SIIGBF flags = SIIGBF.SIIGBF_BIGGERSIZEOK;
            if (thumbnailOnly)
                flags |= SIIGBF.SIIGBF_THUMBNAILONLY;

            int imgHr = factory.GetImage(new SIZE(size, size), flags, out hBitmap);
            if (imgHr != 0 || hBitmap == IntPtr.Zero)
                return null;

            BitmapSource bmp = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hBitmap != IntPtr.Zero)
                DeleteObject(hBitmap);
            if (factory is not null)
                Marshal.ReleaseComObject(factory);
            if (factoryPtr != IntPtr.Zero)
                Marshal.Release(factoryPtr);
        }
    }

    private static BitmapSource? TryDecodeWicThumbnail(string fullPath, int decodeWidth)
    {
        try
        {
            var fi = new FileInfo(fullPath);
            if (!fi.Exists || fi.Length == 0 || fi.Length > 40L * 1024 * 1024)
                return null;

            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.DecodePixelWidth = decodeWidth;
            img.StreamSource = stream;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch
        {
            return null;
        }
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage([In, MarshalAs(UnmanagedType.Struct)] SIZE size, [In] SIIGBF flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct SIZE(int cx, int cy)
    {
        public readonly int cx = cx;
        public readonly int cy = cy;
    }

    [Flags]
    private enum SIIGBF
    {
        SIIGBF_RESIZETOFIT = 0x00,
        SIIGBF_BIGGERSIZEOK = 0x01,
        SIIGBF_MEMORYONLY = 0x02,
        SIIGBF_ICONONLY = 0x04,
        SIIGBF_THUMBNAILONLY = 0x08,
        SIIGBF_INCACHEONLY = 0x10
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        IntPtr pbc,
        ref Guid riid,
        out IntPtr ppv);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}
