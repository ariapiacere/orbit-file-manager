using OrbitFileManager.Models;
using OrbitFileManager.Services.FileOperations;
using OrbitFileManager.Utilities;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>
/// A copy or move whose source and destination are the same place under another spelling (a subst drive, a junction,
/// \\localhost\C$, a hard link) must never copy an item onto itself and then delete "the source", the only copy (DA3).
/// </summary>
public sealed class SamePlaceTransferTests : IDisposable
{
    private readonly string _root = TestDisk.NewRoot("OrbitSamePlace");
    private string? _drive;

    public void Dispose()
    {
        TestDisk.Unsubst(_drive);
        TestDisk.DeleteTree(_root);
    }

    /// <summary>The test root under a subst drive letter ("Q:"), mapped on first use.</summary>
    private string Alias
    {
        get
        {
            if (_drive is null)
            {
                _drive = TestDisk.Subst(_root);
                Assert.True(_drive is not null, "no free drive letter for subst");
            }

            return _drive!;
        }
    }

    private string OnAlias(params string[] parts) => Path.Combine([Alias + @"\", .. parts]);

    private string Dir(params string[] parts)
    {
        string path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(path);
        return path;
    }

    private static string Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private Task<FileOperationJob> Run(IReadOnlyList<string> sources, string destination, bool move, Action onPrompt, int timeoutSeconds = 30) =>
        QueueRunner.RunAsync(_root, sources, destination, move, _ =>
        {
            onPrompt();
            return new ConflictDecision(ConflictResolution.Overwrite, true);
        }, timeoutSeconds: timeoutSeconds);

    // Every real folder of the test is under the root, so links need not be followed (and must not be: no loops).
    private void AssertNoPartFiles() =>
        Assert.Empty(Directory.GetFiles(_root, "*" + FileCopier.PartFileSuffix,
            new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }));

    private static void AssertSkippedCleanly(FileOperationJob job, int prompts)
    {
        Assert.Equal(0, prompts);
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Empty(job.Errors);
        Assert.Empty(job.CreatedPaths);
        Assert.Empty(job.SourcesNotDone); // skipped counts as dealt with
        Assert.Contains("(skipped)", job.ItemsToolTip);
    }

    // ─── Subst alias: the same folder under another drive letter ───────────────

    [Fact]
    public async Task MoveOfAFile_IntoItsOwnFolderUnderAnotherDriveLetter_IsSkipped()
    {
        string file = Write(Path.Combine(_root, "real", "a.txt"), "only copy");
        int prompts = 0;

        var job = await Run([OnAlias("real", "a.txt")], Path.Combine(_root, "real"), move: true, () => prompts++);

        AssertSkippedCleanly(job, prompts);
        Assert.Equal("only copy", File.ReadAllText(file));
        Assert.Single(Directory.GetFileSystemEntries(Path.Combine(_root, "real")));
        AssertNoPartFiles();
    }

    [Fact]
    public async Task MoveOfAFolder_IntoItsOwnParentUnderAnotherDriveLetter_IsSkipped()
    {
        string top = Write(Path.Combine(_root, "real", "qdir", "q1.txt"), "q1");
        string nested = Write(Path.Combine(_root, "real", "qdir", "deep", "q2.txt"), "q2");
        int prompts = 0;

        var job = await Run([OnAlias("real", "qdir")], Path.Combine(_root, "real"), move: true, () => prompts++);

        AssertSkippedCleanly(job, prompts);
        Assert.Equal("q1", File.ReadAllText(top));
        Assert.Equal("q2", File.ReadAllText(nested));
        AssertNoPartFiles();
    }

    [Fact]
    public async Task CopyOfAFile_IntoItsOwnFolderUnderAnotherDriveLetter_MakesACopyName()
    {
        string file = Write(Path.Combine(_root, "real", "n.txt"), "original");
        int prompts = 0;

        var job = await Run([OnAlias("real", "n.txt")], Path.Combine(_root, "real"), move: false, () => prompts++);

        Assert.Equal(0, prompts);
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Empty(job.Errors);
        string copy = Path.Combine(_root, "real", "n - Copy.txt");
        Assert.Equal([copy], job.CreatedPaths);
        Assert.Equal("original", File.ReadAllText(copy));
        Assert.Equal("original", File.ReadAllText(file));
    }

    [Fact]
    public async Task Move_OntoADestinationJunctionThatLeadsToTheSource_IsSkipped()
    {
        string source = Dir("src", "s4", "sub");
        string g = Write(Path.Combine(source, "g.txt"), "g");
        Dir("d4");
        TestDisk.MakeJunction(Path.Combine(_root, "d4", "sub"), source);
        int prompts = 0;

        var job = await Run([source], OnAlias("d4"), move: true, () => prompts++);

        AssertSkippedCleanly(job, prompts);
        Assert.Equal("g", File.ReadAllText(g));
        Assert.True(Directory.Exists(Path.Combine(_root, "d4", "sub")));
        AssertNoPartFiles();
    }

    [Fact]
    public async Task Move_OntoADestinationJunctionThatLeadsIntoTheSource_FailsAsIntoItself()
    {
        string source = Dir("src", "s7");
        string inner = Dir("src", "s7", "inner");
        string top = Write(Path.Combine(source, "top.txt"), "top");
        string deep = Write(Path.Combine(inner, "deep.txt"), "deep");
        string dst = Dir("d7");
        TestDisk.MakeJunction(Path.Combine(dst, "s7"), inner);
        int prompts = 0;

        var job = await Run([source], dst, move: true, () => prompts++);

        Assert.Equal(0, prompts);
        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Contains("into itself", Assert.Single(job.Errors), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("top", File.ReadAllText(top));
        Assert.Equal("deep", File.ReadAllText(deep));
        Assert.Equal(["deep.txt"], Directory.GetFileSystemEntries(inner).Select(Path.GetFileName));
    }

    [Fact]
    public async Task MergeMove_WhereADestinationSubfolderLinksBackIntoTheSource_FailsAndKeepsTheSource()
    {
        string scene = Dir("src", "s5", "scene");
        string top = Write(Path.Combine(scene, "top.txt"), "top");
        string h = Write(Path.Combine(scene, "shots", "h.txt"), "h");
        Dir("d5", "scene");
        TestDisk.MakeJunction(Path.Combine(_root, "d5", "scene", "shots"), Path.Combine(scene, "shots"));
        int prompts = 0;

        var job = await Run([scene], OnAlias("d5"), move: true, () => prompts++);

        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Contains("link into the folder", Assert.Single(job.Errors));
        Assert.Equal([scene], job.SourcesNotDone);
        Assert.Equal("h", File.ReadAllText(h));
        Assert.Equal("top", File.ReadAllText(top));
        Assert.Equal(["h.txt"], Directory.GetFileSystemEntries(Path.Combine(scene, "shots")).Select(Path.GetFileName));
        AssertNoPartFiles();
    }

    // Q: is the root. The source root/a/x/x merges into root/a/x (its own parent, written as Q:/a/x), where the target
    // of its subfolder "x" is the source itself. Copying on would put deep.txt into the source, and deleting the source
    // afterwards would leave no copy of it anywhere.
    [Fact]
    public async Task MergeMove_IntoItsOwnParentUnderAnotherDriveLetter_FailsAndKeepsEveryFile()
    {
        string source = Dir("a", "x", "x");
        string own = Write(Path.Combine(source, "own.txt"), "own");
        string deep = Write(Path.Combine(source, "x", "deep.txt"), "deep");
        int prompts = 0;

        var job = await Run([source], OnAlias("a"), move: true, () => prompts++);

        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Contains("under another name", Assert.Single(job.Errors));
        Assert.Equal([source], job.SourcesNotDone);
        Assert.Equal("own", File.ReadAllText(own));
        Assert.Equal("deep", File.ReadAllText(deep));
        AssertNoPartFiles();
    }

    [Fact]
    public void FileIdentity_ResolvedPath_FollowsASubstDrive()
    {
        string folder = Dir("resolved");
        string other = Dir("other");

        Assert.Equal(Path.GetFullPath(folder), FileIdentity.ResolvedPath(OnAlias("resolved")), StringComparer.OrdinalIgnoreCase);
        Assert.True(FileIdentity.SameResolvedPath(folder, OnAlias("resolved")));
        Assert.Null(FileIdentity.SameResolvedPath(folder, other)); // different paths prove nothing (hard links)
        Assert.Null(FileIdentity.ResolvedPath(Path.Combine(_root, "missing")));
    }

    // A clone, a mounted backup image or a shadow copy keeps the serial and ids of the volume it copies; the device
    // it is read on tells them apart. A subst drive is the same device, so it still counts as the same place.
    [Theory]
    [InlineData(@"\\server\share\@GMT-2026.12.01-10.00.00\x.txt", true, "@GMT-2026.12.01-10.00.00")]
    [InlineData(@"\\?\UNC\server\share\@GMT-2026.12.01-10.00.00\x.txt", true, "@GMT-2026.12.01-10.00.00")]
    [InlineData(@"Z:\proj\@GMT-2026.12.01-10.00.00\x.txt", true, "@GMT-2026.12.01-10.00.00")]
    [InlineData(@"\\?\Z:\@GMT-2026.12.01-10.00.00\x.txt", true, "@GMT-2026.12.01-10.00.00")]
    [InlineData(@"\\server\@GMT-2026.12.01-10.00.00\x.txt", true, null)] // the share's own name
    [InlineData(@"\\server\share\@GMT-notes\x.txt", true, null)]
    [InlineData(@"C:\Backups\@GMT-2026.12.01-10.00.00\proj\x.txt", false, null)] // a local folder, then a link to a share
    public void SnapshotToken_IsReadOnlyFromThePartTheServerGets(string path, bool network, string? expected) =>
        Assert.Equal(expected, FileIdentity.SnapshotTokenOf(path, _ => network));

    [Fact]
    public void FileIdentity_OnTwoCopiesOfAVolume_IsNotTheSameItem()
    {
        var live = new FileIdentity(7, 42, 0, Full: true) { Volume = @"\Device\HarddiskVolume3" };
        var shadow = live with { Volume = @"\Device\HarddiskVolumeShadowCopy1" };

        Assert.False(FileIdentity.Same(live, shadow));
        Assert.True(FileIdentity.Same(live, live with { Volume = null })); // a share: the device says nothing
        Assert.True(FileIdentity.Same(live, live with { Volume = @"\device\harddiskvolume3" }));
        var previousVersion = live with { Volume = "@GMT-2026.12.01-10.00.00" }; // \\server\share\@GMT-…\x
        Assert.False(FileIdentity.Same(live with { Volume = null }, previousVersion));
        Assert.False(FileIdentity.Same(previousVersion, live));
        Assert.True(FileIdentity.Same(previousVersion, previousVersion with { Volume = "@gmt-2026.12.01-10.00.00" }));

        string folder = Dir("volume");
        FileIdentity local = Assert.NotNull(FileIdentity.TryGet(folder));
        Assert.StartsWith(@"\Device\", local.Volume);
        Assert.Equal(local.Volume, Assert.NotNull(FileIdentity.TryGet(OnAlias("volume"))).Volume);
        Assert.True(FileIdentity.SameItem(folder, OnAlias("volume")));
    }

    [Fact]
    public async Task Copy_IntoASubfolderOfItselfUnderAnotherDriveLetter_FailsAsIntoItself()
    {
        string r6 = Dir("r6", "sub");
        Write(Path.Combine(_root, "r6", "f.txt"), "f");
        int prompts = 0;

        var job = await Run([Path.Combine(_root, "r6")], OnAlias("r6", "sub"), move: false, () => prompts++, timeoutSeconds: 10);

        Assert.Equal(JobStatus.CompletedWithErrors, job.Status);
        Assert.Contains("into itself", Assert.Single(job.Errors), StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(r6, "r6")));
        Assert.Empty(Directory.GetFileSystemEntries(r6));
    }

    // ─── Junction alias on the same drive ──────────────────────────────────────

    [Fact]
    public async Task MoveIntoAJunctionAliasOfTheSameFolder_IsSkipped()
    {
        string m = Write(Path.Combine(_root, "real", "m.txt"), "m");
        string x = Write(Path.Combine(_root, "real", "mdir", "x.txt"), "x");
        string alias = Path.Combine(_root, "alias");
        TestDisk.MakeJunction(alias, Path.Combine(_root, "real"));
        int prompts = 0;

        var job = await Run([m, Path.Combine(_root, "real", "mdir")], alias, move: true, () => prompts++);

        AssertSkippedCleanly(job, prompts);
        Assert.Equal("m", File.ReadAllText(m));
        Assert.Equal("x", File.ReadAllText(x));
        Assert.Equal(2, Directory.GetFileSystemEntries(Path.Combine(_root, "real")).Length);
        AssertNoPartFiles();
    }

    // ─── Hard link: the target name is taken by the very same file ─────────────

    [Fact]
    public async Task MoveOfAHardLink_OntoItsOtherName_IsSkipped()
    {
        string a = Write(Path.Combine(_root, "a", "hl.txt"), "shared");
        string b = Path.Combine(Dir("b"), "hl.txt");
        TestDisk.MakeHardLink(b, a);
        int prompts = 0;

        var job = await Run([a], Path.Combine(_root, "b"), move: true, () => prompts++);

        AssertSkippedCleanly(job, prompts);
        Assert.Equal("shared", File.ReadAllText(b));
        Assert.Equal("shared", File.ReadAllText(a));
        AssertNoPartFiles();
    }

    [Fact]
    public async Task CopyOfAHardLink_OntoItsOtherName_MakesACopyName()
    {
        string a = Write(Path.Combine(_root, "a", "hl.txt"), "shared");
        string b = Path.Combine(Dir("b"), "hl.txt");
        TestDisk.MakeHardLink(b, a);
        int prompts = 0;

        var job = await Run([a], Path.Combine(_root, "b"), move: false, () => prompts++);

        Assert.Equal(0, prompts);
        Assert.Equal(JobStatus.Completed, job.Status);
        Assert.Empty(job.Errors);
        string copy = Path.Combine(_root, "b", "hl - Copy.txt");
        Assert.Equal([copy], job.CreatedPaths);
        Assert.Equal("shared", File.ReadAllText(copy));
        Assert.Equal("shared", File.ReadAllText(b));
    }

    // ─── Administrative share: the same folder through \\localhost ─────────────

    [Fact]
    public async Task MoveFromTheAdminShareOfTheSameFolder_KeepsTheFile()
    {
        string file = Write(Path.Combine(_root, "real", "n1.txt"), "only copy");
        string unc = @"\\localhost\" + char.ToUpperInvariant(_root[0]) + "$" + _root[2..];
        if (!Directory.Exists(Path.Combine(unc, "real")))
            return; // the admin share is not reachable here

        int prompts = 0;
        var job = await Run([Path.Combine(unc, "real", "n1.txt")], Path.Combine(_root, "real"), move: true, () => prompts++);

        Assert.Equal("only copy", File.ReadAllText(file));
        AssertSkippedCleanly(job, prompts);
        AssertNoPartFiles();
    }

    // A real folder whose name starts like a Previous Versions token is not a snapshot: through the share it is still
    // the same folder, so the move is skipped (taking it for a snapshot replaced the file with itself and deleted it).
    // The second name has the token's layout in fullwidth digits, which the share opens as an ordinary folder.
    [Theory]
    [InlineData("@GMT-notes")]
    [InlineData("@GMT-\uFF12\uFF10\uFF12\uFF16.\uFF11\uFF12.\uFF10\uFF11-\uFF11\uFF10.\uFF10\uFF10.\uFF10\uFF10")]
    public async Task MoveFromTheAdminShare_OfAFolderNamedLikeASnapshot_KeepsTheFile(string folderName)
    {
        string file = Write(Path.Combine(_root, folderName, "n2.txt"), "only copy");
        string unc = @"\\localhost\" + char.ToUpperInvariant(_root[0]) + "$" + _root[2..];
        if (!Directory.Exists(Path.Combine(unc, folderName)))
            return; // the admin share is not reachable here

        Assert.True(FileIdentity.SameItem(file, Path.Combine(unc, folderName, "n2.txt")));
        Assert.True(FileIdentity.SameItem(Path.Combine(_root, folderName), Path.Combine(unc, folderName)));

        int prompts = 0;
        var job = await Run([Path.Combine(unc, folderName, "n2.txt")], Path.Combine(_root, folderName), move: true, () => prompts++);

        Assert.Equal("only copy", File.ReadAllText(file));
        AssertSkippedCleanly(job, prompts);
        AssertNoPartFiles();
    }

    // ─── FileIdentity ──────────────────────────────────────────────────────────

    [Fact]
    public void FileIdentity_IsTheSameUnderEverySpelling()
    {
        string file = Write(Path.Combine(_root, "real", "a.txt"), "a");
        string other = Write(Path.Combine(_root, "real", "b.txt"), "b");
        TestDisk.MakeJunction(Path.Combine(_root, "alias"), Path.Combine(_root, "real"));
        string hardLink = Path.Combine(Dir("h"), "a-link.txt");
        TestDisk.MakeHardLink(hardLink, file);

        FileIdentity? id = FileIdentity.TryGet(file);
        Assert.NotNull(id);
        Assert.True(FileIdentity.SameItem(file, Path.Combine(_root, "alias", "a.txt")));
        Assert.True(FileIdentity.SameItem(file, OnAlias("real", "a.txt")));
        Assert.True(FileIdentity.SameItem(file, hardLink));
        Assert.True(FileIdentity.SameItem(Path.Combine(_root, "real"), OnAlias("real")));
        Assert.True(FileIdentity.SameItem(Path.Combine(_root, "real"), Path.Combine(_root, "alias")));
        Assert.False(FileIdentity.SameItem(file, other));
        Assert.False(FileIdentity.SameItem(Path.Combine(_root, "real"), Path.Combine(_root, "h")));
        Assert.Null(FileIdentity.SameItem(file, Path.Combine(_root, "real", "missing.txt")));
        Assert.Null(FileIdentity.TryGet(Path.Combine(_root, "missing")));
    }

    [Fact]
    public void FileIdentity_Chain_HoldsTheAncestorsAlongBothSpellings()
    {
        string real = Dir("real", "sub");
        TestDisk.MakeJunction(Path.Combine(_root, "alias"), Path.Combine(_root, "real"));
        IReadOnlyList<FileIdentity> chain = FileIdentity.Chain(OnAlias("alias", "sub"));

        foreach (string ancestor in new[] { real, Path.Combine(_root, "real"), _root, Path.GetPathRoot(_root)! })
        {
            FileIdentity id = FileIdentity.TryGet(ancestor) ?? throw new InvalidOperationException($"no id for '{ancestor}'");
            Assert.True(chain.Any(c => FileIdentity.Same(c, id)), $"'{ancestor}' is missing from the chain");
        }

        FileIdentity unrelated = FileIdentity.TryGet(Dir("unrelated")) ?? throw new InvalidOperationException("no id");
        Assert.DoesNotContain(chain, c => FileIdentity.Same(c, unrelated));
    }

    [Fact]
    public void FileIdentity_Same_ComparesAnOlderIdByItsLow32BitSerialAndIndex()
    {
        var full = new FileIdentity(0x1122_3344_5566_7788UL, 42, 9, Full: true);
        var older = new FileIdentity(0x5566_7788UL, 42, 0, Full: false);

        Assert.True(FileIdentity.Same(full, older));
        Assert.True(FileIdentity.Same(older, full));
        Assert.False(FileIdentity.Same(full, older with { IdLow = 43 }));
        Assert.False(FileIdentity.Same(full, older with { VolumeSerial = 0x5566_7789UL }));
        Assert.True(FileIdentity.Same(full, full with { }));
        Assert.False(FileIdentity.Same(full, full with { IdHigh = 10 }));
        Assert.False(FileIdentity.Same(full, full with { VolumeSerial = 0x9922_3344_5566_7788UL }));
    }
}
