using OrbitFileManager.Models;
using OrbitFileManager.Services.FileOperations;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>What a copy keeps (attributes, dates, the downloaded-from-the-internet mark) and names near the limit.</summary>
public sealed class CopyKeepsMetadataTests : IDisposable
{
    private static readonly DateTime Created = new(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
    private static readonly DateTime Written = new(2002, 3, 4, 5, 6, 7, DateTimeKind.Utc);
    private const string Zone = "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.com/setup.exe\r\n";
    private static readonly string LongFileName = "plate_" + new string('n', 220) + ".exr";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"OrbitCopyMetaTests_{Guid.NewGuid():N}");

    [Fact]
    public void LongFileName_IsNear255Characters() => Assert.Equal(230, LongFileName.Length);

    [Fact]
    public async Task Copy_KeepsAttributesDatesDownloadMarkAndLongNames()
    {
        var (setup, git, longName) = MakeSources();
        string dst = Path.Combine(_root, "dst");
        Directory.CreateDirectory(dst);

        var job = await QueueRunner.RunAsync(_root, [setup, git, longName], dst, move: false);

        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Empty(job.Errors);
        AssertKept(dst);
        Assert.Equal(Zone, File.ReadAllText(setup + ":Zone.Identifier")); // the source is untouched
    }

    [Fact]
    public async Task MoveToAnotherDrive_KeepsThemToo()
    {
        var (setup, git, longName) = MakeSources();
        string otherVolume = Path.Combine(_root, "othervol");
        Directory.CreateDirectory(otherVolume);
        string used = string.Concat(Environment.GetLogicalDrives().Select(d => d[0]));
        char letter = "ZYXWVUTSRQPONMLKJIHGFE".First(c => !used.Contains(c));
        // Another drive letter for the same disk: Windows refuses the rename, so this takes the copy-then-delete path.
        Assert.Equal(0, Subst($"{letter}: \"{otherVolume}\""));
        try
        {
            var job = await QueueRunner.RunAsync(_root, [setup, git, longName], $@"{letter}:\", move: true);

            Assert.Equal(JobStatus.Completed, job.Status);
            Assert.Empty(job.Errors);
            AssertKept(otherVolume);
            Assert.False(File.Exists(setup));
            Assert.False(Directory.Exists(git));
            Assert.False(File.Exists(longName));
        }
        finally
        {
            Subst($"{letter}: /D");
        }
    }

    [Fact]
    public async Task MergingIntoAnExistingFolder_LeavesThatFolderAsItWas()
    {
        string src = Path.Combine(_root, "src", "scene");
        string dst = Path.Combine(_root, "dst");
        Directory.CreateDirectory(Path.Combine(src, "renders"));
        File.WriteAllText(Path.Combine(src, "renders", "f1.exr"), "frame");
        Directory.SetCreationTimeUtc(Path.Combine(src, "renders"), Created);
        File.SetAttributes(src, FileAttributes.Directory | FileAttributes.Hidden);
        Directory.SetCreationTimeUtc(src, Created);

        string existing = Path.Combine(dst, "scene");
        Directory.CreateDirectory(existing);
        var existingCreated = new DateTime(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        Directory.SetCreationTimeUtc(existing, existingCreated);

        var job = await QueueRunner.RunAsync(_root, [src], dst, move: false,
            _ => new ConflictDecision(ConflictResolution.Overwrite, true));

        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Equal(0, (int)(File.GetAttributes(existing) & FileAttributes.Hidden));
        Assert.Equal(existingCreated, Directory.GetCreationTimeUtc(existing));
        // A folder the copy created inside it does get the source's dates.
        Assert.Equal(Created, Directory.GetCreationTimeUtc(Path.Combine(existing, "renders")));
    }

    [Fact]
    public async Task ReadOnlyCopy_IsReplacedByTheNextCopy()
    {
        string src = Path.Combine(_root, "src");
        string dst = Path.Combine(_root, "dst");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(dst);
        string source = Path.Combine(src, "lut.cube");
        File.WriteAllText(source, "v1");
        File.SetAttributes(source, FileAttributes.ReadOnly);

        var first = await QueueRunner.RunAsync(_root, [source], dst, move: false);
        File.SetAttributes(source, FileAttributes.Normal);
        File.WriteAllText(source, "v2");
        File.SetAttributes(source, FileAttributes.ReadOnly);
        var second = await QueueRunner.RunAsync(_root, [source], dst, move: false,
            _ => new ConflictDecision(ConflictResolution.Overwrite, false));

        string target = Path.Combine(dst, "lut.cube");
        Assert.Equal(JobStatus.Completed, first.Status);
        Assert.Equal(JobStatus.Completed, second.Status);
        Assert.Equal("v2", File.ReadAllText(target));
        Assert.True(File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly));
        Assert.Empty(Directory.GetFiles(dst, "*" + FileCopier.PartFileSuffix));
    }

    [Fact]
    public void PartFileName_DoesNotGrowWithTheFileName()
    {
        string part = FileCopier.NewPartFilePath(@"C:\shots");
        string name = Path.GetFileName(part);

        Assert.Equal(44, name.Length);
        Assert.StartsWith(".", name);
        Assert.DoesNotContain("~", name); // a "~" makes .NET look the path up on disk (8.3 names)
        Assert.True(FileCopier.IsPartFile(part));
        Assert.False(FileCopier.IsPartFile(@"C:\shots\plate.exr"));
    }

    [Fact]
    public void LongPath_AddsTheExtendedPrefixOnlyWhenNeeded()
    {
        string tail = new string('x', 250);
        Assert.Equal(@"C:\short\a.txt", FileCopier.LongPath(@"C:\short\a.txt"));
        Assert.Equal(@"\\?\C:\d\" + tail, FileCopier.LongPath(@"C:\d\" + tail));
        Assert.Equal(@"\\?\UNC\nas\share\" + tail, FileCopier.LongPath(@"\\nas\share\" + tail));
        Assert.Equal(@"\\?\C:\d\" + tail, FileCopier.LongPath(@"\\?\C:\d\" + tail));
    }

    [Fact]
    public void CopyFile_ReportsEveryByteOnce()
    {
        string src = Path.Combine(_root, "plate.bin");
        string dst = Path.Combine(_root, "out", "plate.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        byte[] data = new byte[3 * 1024 * 1024 + 17];
        Random.Shared.NextBytes(data);
        File.WriteAllBytes(src, data);

        long reported = 0;
        FileCopier.CopyFile(src, dst, overwrite: false, CancellationToken.None, onBytesCopied: n => reported += n);

        Assert.Equal(data.Length, reported);
        Assert.Equal(data, File.ReadAllBytes(dst));
    }

    [Fact]
    public void CopyFile_CancelledHalfwayLeavesNothing()
    {
        string src = Path.Combine(_root, "big.bin");
        string outDir = Path.Combine(_root, "out");
        Directory.CreateDirectory(outDir);
        File.WriteAllBytes(src, new byte[64 * 1024 * 1024]);
        using var cts = new CancellationTokenSource();
        long reported = 0;

        Assert.ThrowsAny<OperationCanceledException>(() => FileCopier.CopyFile(src, Path.Combine(outDir, "big.bin"),
            overwrite: false, cts.Token, onBytesCopied: n => { reported += n; cts.Cancel(); }));

        Assert.InRange(reported, 1, 64 * 1024 * 1024 - 1);
        Assert.Empty(Directory.GetFileSystemEntries(outDir));
    }

    [Fact]
    public void CopyFile_AFailureInsideTheCopyComesBackAsItself()
    {
        string src = Path.Combine(_root, "clip.mov");
        string outDir = Path.Combine(_root, "out");
        Directory.CreateDirectory(outDir);
        File.WriteAllBytes(src, new byte[4 * 1024 * 1024]);

        var ex = Assert.Throws<InvalidOperationException>(() => FileCopier.CopyFile(src, Path.Combine(outDir, "clip.mov"),
            overwrite: false, CancellationToken.None, onBytesCopied: _ => throw new InvalidOperationException("progress failed")));

        Assert.Equal("progress failed", ex.Message);
        Assert.Empty(Directory.GetFileSystemEntries(outDir));
    }

    // ─── Helpers ───────────────────────────────────────────────────────────────

    private (string Setup, string Git, string LongName) MakeSources()
    {
        string src = Path.Combine(_root, "src");
        Directory.CreateDirectory(src);

        string setup = Path.Combine(src, "setup.exe");
        File.WriteAllText(setup, "installer");
        File.WriteAllText(setup + ":Zone.Identifier", Zone);
        File.SetCreationTimeUtc(setup, Created);
        File.SetLastWriteTimeUtc(setup, Written);
        File.SetAttributes(setup, FileAttributes.Hidden | FileAttributes.ReadOnly | FileAttributes.Archive);

        string git = Path.Combine(src, ".git");
        string refs = Path.Combine(git, "refs");
        Directory.CreateDirectory(refs);
        File.WriteAllText(Path.Combine(git, "HEAD"), "ref: refs/heads/main");
        string pack = Path.Combine(refs, "pack.idx");
        File.WriteAllText(pack, "object");
        File.SetAttributes(pack, FileAttributes.ReadOnly);
        string thumbs = Path.Combine(git, "Thumbs.db"); // hidden + system, not read-only
        File.WriteAllText(thumbs, "cache");
        File.SetAttributes(thumbs, FileAttributes.Hidden | FileAttributes.System);
        string empty = Path.Combine(git, "FETCH_HEAD"); // no content at all
        File.WriteAllText(empty, "");
        File.SetCreationTimeUtc(empty, Created);
        foreach (string folder in new[] { refs, git })
        {
            Directory.SetCreationTimeUtc(folder, Created);
            Directory.SetLastWriteTimeUtc(folder, Written);
        }
        File.SetAttributes(git, FileAttributes.Directory | FileAttributes.Hidden);

        string longName = Path.Combine(src, LongFileName);
        File.WriteAllText(longName, "long");
        return (setup, git, longName);
    }

    private static void AssertKept(string dst)
    {
        string setup = Path.Combine(dst, "setup.exe");
        Assert.Equal(FileAttributes.Hidden | FileAttributes.ReadOnly | FileAttributes.Archive,
            File.GetAttributes(setup) & FileCopier.CopiedAttributes);
        Assert.Equal(Created, File.GetCreationTimeUtc(setup));
        Assert.Equal(Written, File.GetLastWriteTimeUtc(setup));
        Assert.Equal(Zone, File.ReadAllText(setup + ":Zone.Identifier"));
        Assert.Equal("installer", File.ReadAllText(setup));

        string git = Path.Combine(dst, ".git");
        Assert.True(File.GetAttributes(git).HasFlag(FileAttributes.Hidden));
        Assert.Equal(Created, Directory.GetCreationTimeUtc(git));
        Assert.Equal(Written, Directory.GetLastWriteTimeUtc(git));
        Assert.Equal(Written, Directory.GetLastWriteTimeUtc(Path.Combine(git, "refs")));
        Assert.True(File.GetAttributes(Path.Combine(git, "refs", "pack.idx")).HasFlag(FileAttributes.ReadOnly));
        Assert.Equal(FileAttributes.Hidden | FileAttributes.System,
            File.GetAttributes(Path.Combine(git, "Thumbs.db")) & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly));
        Assert.Equal(0, new FileInfo(Path.Combine(git, "FETCH_HEAD")).Length);
        Assert.Equal(Created, File.GetCreationTimeUtc(Path.Combine(git, "FETCH_HEAD")));

        Assert.Equal("long", File.ReadAllText(Path.Combine(dst, LongFileName)));
        Assert.Empty(Directory.GetFiles(dst, "*" + FileCopier.PartFileSuffix, SearchOption.AllDirectories));
    }

    private static int Subst(string args)
    {
        using var process = Process.Start(new ProcessStartInfo("subst.exe", args) { UseShellExecute = false, CreateNoWindow = true })!;
        process.WaitForExit(10_000);
        return process.ExitCode;
    }

    public void Dispose()
    {
        if (!Directory.Exists(_root))
            return;
        foreach (string path in Directory.EnumerateFileSystemEntries(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(path, File.GetAttributes(path) & ~(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System));
        Directory.Delete(_root, recursive: true);
    }
}
