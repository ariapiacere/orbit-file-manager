using OrbitFileManager.Services.Settings;
using OrbitFileManager.Utilities;
using System.Diagnostics;
using System.IO;
using Xunit;

namespace OrbitFileManager.Tests;

/// <summary>Offline network paths must never freeze the window or be forgotten.</summary>
public sealed class OfflinePathTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"OrbitOfflineTests_{Guid.NewGuid():N}");

    [Fact]
    public async Task Probe_TellsFoldersFilesAndMissingPathsApart()
    {
        Directory.CreateDirectory(_root);
        string file = Path.Combine(_root, "a.txt");
        File.WriteAllText(file, "x");

        Assert.Equal(PathKind.Directory, await PathProbe.GetKindAsync(_root));
        Assert.Equal(PathKind.File, await PathProbe.GetKindAsync(file));
        Assert.Equal(PathKind.Missing, await PathProbe.GetKindAsync(Path.Combine(_root, "nope")));
        Assert.Equal(PathKind.Missing, await PathProbe.GetKindAsync("  "));
        Assert.True(await PathProbe.DirectoryExistsAsync(_root));
        Assert.False(await PathProbe.DirectoryExistsAsync(file));
    }

    [Trait("Category", "Timing")] // wall-clock budget: skipped on shared CI machines
    [Fact]
    public async Task Probe_GivesUpOnASilentServerAndRemembersIt()
    {
        string server = $@"\\offline-{Guid.NewGuid():N}";
        int calls = 0;
        PathKind Hang(string _)
        {
            Interlocked.Increment(ref calls);
            Thread.Sleep(3000); // an offline share takes ~20 s to fail
            return PathKind.Missing;
        }

        var watch = Stopwatch.StartNew();
        Assert.Equal(PathKind.Unreachable, await PathProbe.GetKindAsync($@"{server}\share\a", Hang, TimeSpan.FromMilliseconds(200)));
        Assert.InRange(watch.ElapsedMilliseconds, 150, 2000);
        Assert.True(PathProbe.IsKnownUnreachable($@"{server}\other\b"));

        // Another folder on the same server answers at once, without asking the server again.
        watch.Restart();
        Assert.Equal(PathKind.Unreachable, await PathProbe.GetKindAsync($@"{server}\other\b", Hang, TimeSpan.FromSeconds(5)));
        Assert.True(watch.ElapsedMilliseconds < 100, $"{watch.ElapsedMilliseconds} ms");
        Assert.Equal(1, calls);

        // Another server is asked normally.
        Assert.Equal(PathKind.Directory, await PathProbe.GetKindAsync($@"\\other-{Guid.NewGuid():N}\s", _ => PathKind.Directory));
    }

    [Theory]
    [InlineData(@"\\nas01\projects\a\b", @"\\nas01")]
    [InlineData(@"\\nas01", @"\\nas01")]
    [InlineData(@"Z:\shots\sc01", "Z:")]
    [InlineData(@"z:", "z:")]
    public void Probe_MarksAWholeServerOrDrive(string path, string expected) =>
        Assert.Equal(expected, PathProbe.LocationKey(path));

    [Trait("Category", "Timing")] // wall-clock budget: skipped on shared CI machines
    [Fact]
    public void SavingSettings_KeepsAnOfflineStartFolderAndDoesNotTouchIt()
    {
        var paths = new AppPathsService(Path.Combine(_root, "app"));
        var settings = new SettingsService(paths, new StructuredLogger(paths));
        settings.Load();

        // 192.0.2.x is reserved for documentation: nothing answers there. Checking it would take ~20 s.
        const string offline = @"\\192.0.2.1\projects\start";
        settings.Current.DefaultStartPath = offline;
        var watch = Stopwatch.StartNew();
        Assert.True(settings.Save());
        Assert.True(watch.ElapsedMilliseconds < 1000, $"Save took {watch.ElapsedMilliseconds} ms");

        var reloaded = new SettingsService(paths, new StructuredLogger(paths));
        reloaded.Load();
        Assert.Equal(offline, reloaded.Current.DefaultStartPath);
    }

    [Fact]
    public void SavingSettings_FillsInAMissingStartFolder()
    {
        var paths = new AppPathsService(Path.Combine(_root, "app"));
        var settings = new SettingsService(paths, new StructuredLogger(paths));
        settings.Load();
        settings.Current.DefaultStartPath = "";
        settings.Save();
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), settings.Current.DefaultStartPath);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
        }
    }
}
