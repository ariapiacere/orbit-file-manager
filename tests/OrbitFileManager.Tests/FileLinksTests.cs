using OrbitFileManager.Utilities;
using System.IO;
using System.IO.Enumeration;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>
/// Only a name-surrogate reparse point is a link (GX1). Other reparse points, such as cloud-sync folders, hold real content.
/// A third-party tag on a temp folder stands in for those (no sync app or admin rights needed).
/// </summary>
public sealed class FileLinksTests : IDisposable
{
    private readonly string _root = TestDisk.NewRoot("OrbitFileLinks");

    public void Dispose() => TestDisk.DeleteTree(_root);

    [Fact]
    public void APlainFolder_IsNotALink()
    {
        string plain = Path.Combine(_root, "plain");
        Directory.CreateDirectory(plain);

        Assert.False(FileLinks.IsLink(new DirectoryInfo(plain)));
        Assert.False(FileLinks.IsLink(plain, File.GetAttributes(plain)));
        Assert.Equal(0u, FileLinks.TryGetReparseTag(plain));
    }

    [Fact]
    public void TryIsLink_AnswersNullOnlyWhenItCannotTell()
    {
        string plain = Path.Combine(_root, "plain2");
        string target = Path.Combine(_root, "target2");
        string link = Path.Combine(_root, "link2");
        string cloud = Path.Combine(_root, "cloud2");
        Directory.CreateDirectory(plain);
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(cloud);
        TestDisk.MakeJunction(link, target);
        TestDisk.SetReparseTag(cloud, TestDisk.NonLinkTag);

        Assert.False(FileLinks.TryIsLink(new DirectoryInfo(plain)));
        Assert.True(FileLinks.TryIsLink(new DirectoryInfo(link)));
        Assert.False(FileLinks.TryIsLink(new DirectoryInfo(cloud)));
        Assert.Null(FileLinks.TryIsLink(new DirectoryInfo(Path.Combine(_root, "missing"))));
        // The walkers' rule stays "a link when unsure", so nothing follows an item that cannot be read.
        Assert.True(FileLinks.IsLink(new DirectoryInfo(Path.Combine(_root, "missing"))));
    }

    [Fact]
    public void AJunction_IsALink()
    {
        string target = Path.Combine(_root, "target");
        string link = Path.Combine(_root, "link");
        Directory.CreateDirectory(target);
        TestDisk.MakeJunction(link, target);

        Assert.True(FileLinks.IsLink(new DirectoryInfo(link)));
        Assert.True(FileLinks.IsLink(link, File.GetAttributes(link)));
        Assert.Equal(0xA0000003u, FileLinks.TryGetReparseTag(link));
    }

    [Fact]
    public void ABrokenJunction_IsStillALink()
    {
        string link = Path.Combine(_root, "broken");
        TestDisk.MakeBrokenJunction(link, Path.Combine(_root, "gone"));

        Assert.True(Directory.Exists(link));
        Assert.True(FileLinks.IsLink(new DirectoryInfo(link)));
        Assert.True(FileLinks.IsLink(link, File.GetAttributes(link)));
    }

    [Fact]
    public void ANonLinkReparseFolder_IsNotALink_AndItsContentIsReadable()
    {
        string cloud = Path.Combine(_root, "cloud");
        Directory.CreateDirectory(cloud);
        File.WriteAllText(Path.Combine(cloud, "inside.txt"), "content");
        TestDisk.SetReparseTag(cloud, TestDisk.NonLinkTag);

        var info = new DirectoryInfo(cloud);
        Assert.True((info.Attributes & FileAttributes.ReparsePoint) != 0, "the fixture must carry the ReparsePoint attribute");
        Assert.Null(info.LinkTarget);
        Assert.Equal(TestDisk.NonLinkTag, FileLinks.TryGetReparseTag(cloud));
        Assert.False(FileLinks.IsLink(info));
        Assert.False(FileLinks.IsLink(cloud, info.Attributes));
        Assert.Equal(["inside.txt"], Directory.EnumerateFiles(cloud).Select(Path.GetFileName));
    }

    [Fact]
    public void AnUnknownNameSurrogate_IsALink()
    {
        string odd = Path.Combine(_root, "odd");
        Directory.CreateDirectory(odd);
        TestDisk.SetReparseTag(odd, TestDisk.UnknownLinkTag);

        Assert.Equal(TestDisk.UnknownLinkTag, FileLinks.TryGetReparseTag(odd));
        Assert.True(FileLinks.IsLink(new DirectoryInfo(odd)));
        Assert.True(FileLinks.IsLink(odd, File.GetAttributes(odd)));
    }

    [Fact]
    public void AMissingItem_CountsAsALink_SoNothingFollowsIt()
    {
        Assert.True(FileLinks.IsLink(new DirectoryInfo(Path.Combine(_root, "missing"))));
    }

    [Theory]
    [InlineData(0xA0000003u, true)]  // junction (mount point)
    [InlineData(0xA000000Cu, true)]  // symbolic link
    [InlineData(0xA000001Du, true)]  // WSL symbolic link
    [InlineData(0x9000001Au, false)] // cloud files placeholder
    [InlineData(0x80000021u, false)] // cloud sync placeholder (another vendor tag)
    [InlineData(0x8000001Bu, false)] // app execution alias
    [InlineData(0x80000013u, false)] // deduplicated file
    public void IsNameSurrogate_FollowsTheTagBit(uint tag, bool expected) =>
        Assert.Equal(expected, FileLinks.IsNameSurrogate(tag));

    [Fact]
    public void IsLink_InsideAnEnumeration_AgreesWithTheOtherOverloads()
    {
        string plain = Path.Combine(_root, "plain");
        string target = Path.Combine(_root, "target");
        string cloud = Path.Combine(_root, "cloud");
        string odd = Path.Combine(_root, "odd");
        Directory.CreateDirectory(plain);
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(cloud);
        Directory.CreateDirectory(odd);
        File.WriteAllText(Path.Combine(cloud, "inside.txt"), "content");
        File.WriteAllText(Path.Combine(_root, "file.txt"), "file");
        TestDisk.SetReparseTag(cloud, TestDisk.NonLinkTag);
        TestDisk.SetReparseTag(odd, TestDisk.UnknownLinkTag);
        TestDisk.MakeJunction(Path.Combine(_root, "junction"), target);
        TestDisk.MakeBrokenJunction(Path.Combine(_root, "broken"), Path.Combine(_root, "gone"));

        var found = new FileSystemEnumerable<(string Name, bool IsLink, string FullPath)>(
                _root,
                (ref FileSystemEntry entry) => (entry.FileName.ToString(), FileLinks.IsLink(ref entry), entry.ToFullPath()),
                new EnumerationOptions { AttributesToSkip = 0 })
            .ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);

        var expected = new Dictionary<string, bool>
        {
            ["plain"] = false, ["target"] = false, ["cloud"] = false, ["file.txt"] = false,
            ["odd"] = true, ["junction"] = true, ["broken"] = true
        };
        Assert.Equal(expected.Keys.Order(), found.Keys.Order());
        foreach (var (name, isLink) in expected)
        {
            Assert.True(isLink == found[name].IsLink, $"'{name}': enumeration said {found[name].IsLink}");
            FileSystemInfo info = name == "file.txt" ? new FileInfo(found[name].FullPath) : new DirectoryInfo(found[name].FullPath);
            Assert.True(isLink == FileLinks.IsLink(info), $"'{name}': FileSystemInfo overload disagrees");
        }
    }
}
