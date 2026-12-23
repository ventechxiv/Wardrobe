using System.Collections.Concurrent;
using Wardrobe.Contracts.Engine;
using Wardrobe.Core.Formats.Penumbra;
using Wardrobe.Core.Library;

namespace Wardrobe.Core.Tests;

public sealed class ModMetaWatcherTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("wardrobe-watch-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Mod A/meta.json", "Mod A")] // GetFullPath below turns / into \ on Windows
    [InlineData("[T-Mi] Eyes [6 options]/META.JSON", "[T-Mi] Eyes [6 options]")]
    [InlineData("Mod A/sub/meta.json", null)]
    [InlineData("meta.json", null)]
    [InlineData("Mod A/default_mod.json", null)]
    [InlineData("../Other/meta.json", null)]
    public void Maps_only_top_level_meta_json_to_its_mod(string relative, string? expected)
    {
        var id = ModMetaWatcher.TryGetModId(root.FullName, Path.GetFullPath(Path.Combine(root.FullName, relative)));
        Assert.Equal(expected, id?.Directory);
    }

    [Fact]
    public async Task Reports_mod_when_its_meta_json_is_rewritten()
    {
        var mod = Directory.CreateDirectory(Path.Combine(root.FullName, "Some Mod"));
        var meta = Path.Combine(mod.FullName, "meta.json");
        await File.WriteAllTextAsync(meta, """{ "Name": "Old" }""", Ct);

        var seen = new ConcurrentQueue<ModId>();
        using var watcher = new ModMetaWatcher(root.FullName, seen.Enqueue);

        await File.WriteAllTextAsync(meta, """{ "Name": "New name" }""", Ct);
        await File.WriteAllTextAsync(Path.Combine(mod.FullName, "notes.txt"), "ignored", Ct);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (seen.IsEmpty && DateTime.UtcNow < deadline)
            await Task.Delay(20, Ct);

        Assert.NotEmpty(seen);
        Assert.All(seen, id => Assert.Equal("Some Mod", id.Directory));
    }

    [Fact]
    public async Task Metadata_change_reindexes_the_mod()
    {
        var e = new FakeEngine();
        e.InstalledMods[new ModId("a")] = "Renamed";
        var store = new RecordingStore();

        await new LibraryIndexer(e, store).ApplyChangesAsync([new ModChange(ModChangeKind.MetadataChanged, new ModId("a"), null)], Ct);

        Assert.Equal("Renamed", store.Incrementals.Single().Upserts.Single().Name);
    }

    [Fact]
    public async Task Metadata_change_for_deleted_mod_is_not_resurrected()
    {
        var e = new FakeEngine();
        e.InstalledMods[new ModId("a")] = "Still listed for a moment";
        var store = new RecordingStore();

        await new LibraryIndexer(e, store).ApplyChangesAsync(
        [
            new ModChange(ModChangeKind.Deleted, new ModId("a"), null),
            new ModChange(ModChangeKind.MetadataChanged, new ModId("a"), null),
        ], Ct);

        var (upserts, removed) = store.Incrementals.Single();
        Assert.Empty(upserts);
        Assert.Equal("a", removed.Single().Directory);
    }

    public void Dispose()
    {
        try { root.Delete(recursive: true); } catch (IOException) { }
    }
}
