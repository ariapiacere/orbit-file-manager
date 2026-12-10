using OrbitFileManager.Models;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Services.FileSystem;
using OrbitFileManager.Services.Preview;
using OrbitFileManager.Services.Settings;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>Batch rename plans without asking the disk per item, puts every name back when a rename fails halfway, and
/// image previews decode once at preview size.</summary>
public sealed class RenameAndPreviewSpeedTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly StructuredLogger _logger;

    public RenameAndPreviewSpeedTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"OrbitRenameSpeedTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        _logger = new StructuredLogger(new AppPathsService(Path.Combine(_tempRoot, "_app")));
    }

    [Fact]
    public void Plan_For5000Items_ListsTheirFolderOnce_AndChecksCollisionsAgainstIt()
    {
        // The folder does not exist: the plan must not need the disk at all.
        string folder = Path.Combine(_tempRoot, "not-on-disk");
        var sources = Enumerable.Range(0, 5000)
            .Select(i => new RenameSource(Path.Combine(folder, $"shot_{i:D5}.exr"), IsDirectory: false))
            .Append(new RenameSource(Path.Combine(folder, "renders"), IsDirectory: true))
            .ToList();

        int listings = 0;
        var existing = FolderNames.Read(
            sources.Select(s => Path.GetDirectoryName(s.FullPath)!),
            f =>
            {
                listings++;
                // Already there and not renamed: "v2_shot_00007.exr". Also there but part of the batch: the sources.
                return sources.Select(s => Path.GetFileName(s.FullPath)).Append("V2_SHOT_00007.EXR");
            });
        Assert.Equal(1, listings);
        Assert.Equal(1, existing.FolderCount);

        var svc = new BatchRenameService(_logger);
        var plan = svc.BuildPlan(sources, new BatchRenameOptions { Prefix = "v2_", PreserveExtension = true }, existing);

        Assert.Equal(5001, plan.Items.Count);
        Assert.Equal("v2_shot_00000.exr", plan.Items[0].NewName);
        Assert.True(plan.Items[^1].IsDirectory);
        Assert.Equal("v2_renders", plan.Items[^1].NewName);
        var clash = Assert.Single(plan.Items, i => i.HasError);
        Assert.Equal("shot_00007.exr", clash.OriginalName);
        Assert.False(plan.CanApply);

        // Taking the name of another item in the batch is not a collision: that item is renamed too.
        var chain = svc.BuildPlan(
            [new RenameSource(Path.Combine(folder, "a"), false), new RenameSource(Path.Combine(folder, "x_a"), false)],
            new BatchRenameOptions { Prefix = "x_" },
            FolderNames.Read([folder], _ => ["a", "x_a"]));
        Assert.True(chain.CanApply);
        Assert.Equal("x_a", chain.Items[0].NewName);
    }

    [Fact]
    public void FolderNames_ReadsHiddenEntries()
    {
        string hidden = Path.Combine(_tempRoot, "secret.txt");
        File.WriteAllText(hidden, "x");
        File.SetAttributes(hidden, FileAttributes.Hidden);

        var names = FolderNames.Read([_tempRoot]);
        Assert.True(names.Contains(_tempRoot, "SECRET.TXT"));
        Assert.False(names.Contains(_tempRoot, "other.txt"));
    }

    [Fact]
    public async Task Rename_FailingInItsSecondStep_PutsBackEveryName_IncludingTheOnesAlreadyRenamed()
    {
        string dir = Path.Combine(_tempRoot, "halfway");
        Directory.CreateDirectory(dir);
        string[] names = ["a.txt", "b.txt", "c.txt"];
        foreach (string n in names)
            File.WriteAllText(Path.Combine(dir, n), n);

        var svc = new BatchRenameService(_logger);
        var plan = svc.BuildPlan(names.Select(n => Path.Combine(dir, n)).ToList(), new BatchRenameOptions { Prefix = "x_" });
        Assert.True(plan.CanApply);

        // Something takes the last new name after the plan was made: a and b are renamed before c fails.
        File.WriteAllText(Path.Combine(dir, "x_c.txt"), "blocker");

        var (ok, count, error) = await svc.ExecutePlanAsync(plan);

        Assert.False(ok);
        Assert.Equal(0, count);
        Assert.Contains("Every item has its original name again", error);
        foreach (string n in names)
            Assert.Equal(n, File.ReadAllText(Path.Combine(dir, n)));
        Assert.Equal("blocker", File.ReadAllText(Path.Combine(dir, "x_c.txt")));
        Assert.Equal(4, Directory.GetFiles(dir).Length); // no x_a, x_b or temporary names left
        Assert.False(svc.CanUndo);
    }

    [Fact]
    public async Task Undo_ThatCannotRun_KeepsTheBatch_AndPutsBackEveryNameItMoved()
    {
        string dir = Path.Combine(_tempRoot, "undo");
        Directory.CreateDirectory(dir);
        string[] names = ["a.txt", "b.txt", "c.txt"];
        foreach (string n in names)
            File.WriteAllText(Path.Combine(dir, n), n);

        var svc = new BatchRenameService(_logger);
        var (ok, _, error) = await svc.ExecutePlanAsync(
            svc.BuildPlan(names.Select(n => Path.Combine(dir, n)).ToList(), new BatchRenameOptions { Prefix = "x_" }));
        Assert.True(ok, error);

        // An old name is taken again: the undo refuses before touching anything, and stays available.
        string blocker = Path.Combine(dir, "c.txt");
        File.WriteAllText(blocker, "blocker");
        var (refused, _, refusal) = await svc.UndoLastBatchAsync();
        Assert.False(refused);
        Assert.Contains("now exists", refusal);
        Assert.True(svc.CanUndo);
        File.Delete(blocker);

        // The last renamed file is held open by another program: a and b are moved before c fails, and get their
        // names back.
        using (new FileStream(Path.Combine(dir, "x_c.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var (undone, _, undoError) = await svc.UndoLastBatchAsync();
            Assert.False(undone);
            Assert.Contains("Every item has its original name again", undoError);
        }
        foreach (string n in names)
            Assert.Equal(n, File.ReadAllText(Path.Combine(dir, "x_" + n)));
        Assert.Equal(3, Directory.GetFiles(dir).Length);
        Assert.True(svc.CanUndo);

        var (retried, restored, retryError) = await svc.UndoLastBatchAsync();
        Assert.True(retried, retryError);
        Assert.Equal(3, restored);
        foreach (string n in names)
            Assert.Equal(n, File.ReadAllText(Path.Combine(dir, n)));
        Assert.False(svc.CanUndo);
    }

    [Fact]
    public async Task ImagePreview_OfALargePhoto_IsDecodedAtPreviewWidth_AndReportsTheRealSize()
    {
        const int Width = 4800, Height = 3200;
        string jpg = Path.Combine(_tempRoot, "plate.jpg");
        var pixels = new byte[Width * Height];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = (byte)(i % Width * 255 / Width);
        using (var fs = File.Create(jpg))
        {
            var encoder = new JpegBitmapEncoder { QualityLevel = 70 };
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Gray8, null, pixels, Width)));
            encoder.Save(fs);
        }

        var fi = new FileInfo(jpg);
        var preview = await new PreviewService(new ShellIntegrationService()).LoadPreviewAsync(new FileEntryItem
        {
            Name = fi.Name,
            FullPath = fi.FullName,
            Extension = ".jpg",
            SizeBytes = fi.Length,
            FormattedSize = "-",
            TypeDescription = "JPEG image",
            AttributesSummary = "-",
            ModifiedTime = fi.LastWriteTime,
            CreatedTime = fi.CreationTime
        }, CancellationToken.None);

        Assert.Equal(PreviewKind.Image, preview.Kind);
        Assert.Equal(Width, preview.PixelWidth);
        Assert.Equal(Height, preview.PixelHeight);
        var bitmap = Assert.IsAssignableFrom<BitmapSource>(preview.ImagePreview);
        Assert.Equal(1200, bitmap.PixelWidth);
        Assert.Equal(800, bitmap.PixelHeight);
        Assert.True(bitmap.IsFrozen);

        // The file is not held open.
        File.Delete(jpg);
    }

    // An image another program holds open (an antivirus scan, a sync client) gives no picture, and the fallback was a
    // plain Binary preview: kept for the unchanged file, it stayed up after the lock was gone until the user reselected.
    // A preview that fell back says so and is tried again by the next reload; a real binary file is not.
    [Fact]
    public async Task Preview_OfAFileThatCouldNotBeRead_IsMarkedToBeTriedAgain()
    {
        string png = Path.Combine(_tempRoot, "locked.png");
        var pixels = new byte[32 * 16 * 4];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = (byte)(i % 4 == 3 ? 255 : i * 7 % 251);
        using (var fs = File.Create(png))
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(32, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 32 * 4)));
            encoder.Save(fs);
        }
        string dll = Path.Combine(_tempRoot, "plugin.dll");
        File.WriteAllBytes(dll, [(byte)'M', (byte)'Z', 0, 0, 1, 2, 3]);
        var service = new PreviewService(new ShellIntegrationService());

        FilePreviewData locked;
        using (new FileStream(png, FileMode.Open, FileAccess.Read, FileShare.None))
            locked = await service.LoadPreviewAsync(Entry(png), CancellationToken.None);
        FilePreviewData free = await service.LoadPreviewAsync(Entry(png), CancellationToken.None);
        FilePreviewData binary = await service.LoadPreviewAsync(Entry(dll), CancellationToken.None);

        Assert.Equal(PreviewKind.Binary, locked.Kind); // not an Error: the fallback said nothing about the lock
        Assert.True(locked.IsFallback);
        Assert.True(locked.RetryOnReload);
        Assert.Equal(PreviewKind.Image, free.Kind);
        Assert.False(free.RetryOnReload);
        Assert.Equal(PreviewKind.Binary, binary.Kind);
        Assert.False(binary.RetryOnReload);
        Assert.True(new FilePreviewData { Kind = PreviewKind.Error }.RetryOnReload);

        static FileEntryItem Entry(string path)
        {
            var fi = new FileInfo(path);
            return new FileEntryItem
            {
                Name = fi.Name,
                FullPath = fi.FullName,
                Extension = fi.Extension,
                SizeBytes = fi.Length,
                FormattedSize = "-",
                TypeDescription = "-",
                AttributesSummary = "-",
                ModifiedTime = fi.LastWriteTime,
                CreatedTime = fi.CreationTime
            };
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch { }
    }
}
