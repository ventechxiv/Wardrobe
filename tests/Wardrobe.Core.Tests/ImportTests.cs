using System.IO.Compression;
using System.Text;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Imports;
using Wardrobe.Core.Formats.Penumbra;
using Wardrobe.Core.Imports;

namespace Wardrobe.Core.Tests;

internal static class Zips
{
    /// <summary>Entry date for every test zip, so the same call always gives the same bytes (and hash).</summary>
    private static readonly DateTimeOffset FixedTime = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public static byte[] Make(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, data) in entries)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.SmallestSize);
                entry.LastWriteTime = FixedTime; // otherwise "now": two calls straddling a 2-second boundary would differ
                using var s = entry.Open();
                s.Write(data);
            }

        return ms.ToArray();
    }

    public static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

    public static byte[] PenumbraV4(string name = "Fireworks - by Solona")
        => Make(("meta.json", Text($$"""{ "FileVersion": 4, "Name": "{{name}}", "Author": "Solona", "Version": "1.0.0", "Groups": [] }""")),
            ("Body Retarget/Bibo L/chara/equipment/e0485/model/c0201e0485_top.mdl", new byte[64]));

    public static byte[] TexTools()
        => Make(("TTMPL.mpl", Text("""{"TTMPVersion":"2.0w","Name":"[MA]Cowkini","Author":"Miss Anthropia","Version":"1.0.0"}""")), ("TTMPD.mpd", new byte[32]));
}

public sealed class PackageInspectorTests
{
    private static InspectionResult Inspect(byte[] data) => PackageInspector.Inspect(new MemoryStream(data), PackageInspector.Default);

    [Fact]
    public void Penumbra_v4_package_with_only_meta_json_is_recognised()
    {
        var r = Inspect(Zips.PenumbraV4());
        Assert.Equal(PackageKind.PenumbraPackage, r.Kind);
        Assert.Equal(new PackageInfo("Fireworks - by Solona", "Solona", "1.0.0"), r.Info);
        Assert.True(r.IsInstallable);
    }

    [Fact]
    public void Older_penumbra_package_with_default_mod_json_is_recognised()
    {
        var r = Inspect(Zips.Make(("meta.json", Zips.Text("""{"FileVersion":3}""")), ("default_mod.json", Zips.Text("{}"))));
        Assert.Equal(PackageKind.PenumbraPackage, r.Kind);
        Assert.Null(r.Info!.Name);
    }

    [Fact]
    public void TexTools_pack_reads_name_author_version()
    {
        var r = Inspect(Zips.TexTools());
        Assert.Equal(PackageKind.TexToolsPackage, r.Kind);
        Assert.Equal(new PackageInfo("[MA]Cowkini", "Miss Anthropia", "1.0.0"), r.Info);
    }

    [Fact]
    public void Old_ttmp_with_json_lines_uses_the_first_line()
    {
        var r = Inspect(Zips.Make(("TTMPL.mpl", Zips.Text("{\"Name\":\"Old pack\",\"Author\":\"A\"}\n{\"FullPath\":\"x\"}\n"))));
        Assert.Equal("Old pack", r.Info!.Name);
    }

    [Fact]
    public void Container_lists_nested_packages_to_choose_from()
    {
        var r = Inspect(Zips.Make(
            ("[TSAV] [DT] Tactical Hypno Visor on Wrist (Dyeable).pmp", Zips.PenumbraV4("Wrist")),
            ("[TSAV] [DT] Tactical Hypno Visor on Facewear (Dyeable).pmp", Zips.PenumbraV4("Facewear")),
            ("readme.pdf", new byte[10])));
        Assert.Equal(PackageKind.Container, r.Kind);
        Assert.Equal(2, r.Nested.Count);
        Assert.False(r.IsInstallable);
    }

    [Fact]
    public void Zip_without_packages_is_not_a_mod()
        => Assert.Equal(PackageKind.NotAMod, Inspect(Zips.Make(("music.mp3", new byte[10]))).Kind);

    [Theory]
    [InlineData("../evil.pmp")]
    [InlineData("a/../../evil.pmp")]
    [InlineData("/abs/evil.pmp")]
    [InlineData("C:/evil.pmp")]
    [InlineData("..\\evil.pmp")]
    [InlineData("mod.pmp:hidden")]
    [InlineData("folder/CON.pmp")]
    [InlineData("nul")]
    public void Unsafe_entry_names_are_rejected(string name)
    {
        var r = Inspect(Zips.Make((name, new byte[10])));
        Assert.Equal(PackageKind.Rejected, r.Kind);
        Assert.Contains("Unsafe path", r.Problem);
    }

    [Fact]
    public void Archives_that_unpack_too_large_and_entry_floods_are_rejected()
    {
        var big = Zips.Make(("big.pmp", new byte[4 << 20]));
        var bomb = PackageInspector.Inspect(new MemoryStream(big), new PackageInspector.Limits(MaxTotalUncompressed: 3 << 20));
        Assert.Equal(PackageKind.Rejected, bomb.Kind);
        Assert.Contains("would unpack to more", bomb.Problem);

        var flood = PackageInspector.Inspect(new MemoryStream(Zips.Make(("a", [1]), ("b", [2]), ("c", [3]))), new PackageInspector.Limits(MaxEntries: 2));
        Assert.Contains("Too many files", flood.Problem);
    }

    [Fact]
    public void Plain_textures_that_compress_very_well_are_fine()
    {
        var mod = Zips.Make(("meta.json", Zips.Text("""{ "FileVersion": 4, "Name": "Plain", "Groups": [] }""")), ("tex/plain_mask.tex", new byte[4 << 20]));
        Assert.True(mod.Length < (4 << 20) / 500);
        Assert.Equal(PackageKind.PenumbraPackage, Inspect(mod).Kind);
    }

    [Fact]
    public void Sevenzip_archives_are_containers_of_their_packages_and_broken_ones_are_rejected()
    {
        var r = Inspect(SevenZipFixture);
        Assert.Equal(PackageKind.Container, r.Kind);
        Assert.Equal("Bibo/Seven Top.pmp", Assert.Single(r.Nested).EntryPath);
        // Only a signature, no archive behind it: damaged, never thrown.
        Assert.Equal(PackageKind.Rejected, Inspect([0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4]).Kind);
        Assert.Contains(Inspect("Rar!\u001a\u0007\0"u8.ToArray()).Kind, new[] { PackageKind.Rejected, PackageKind.NotAMod }); // empty RAR: nothing to import
        Assert.Equal(PackageKind.NotAMod, Inspect("hello world"u8.ToArray()).Kind);
    }

    /// <summary>A real .7z (made with libarchive): "Bibo/Seven Top.pmp" (a FileVersion 4 package named "Seven Top") and readme.txt.</summary>
    internal static readonly byte[] SevenZipFixture = Convert.FromBase64String(
        "N3q8ryccAAMtzuY6WgEAAAAAAAAjAAAAAAAAADFgXQAANBpGElBICjBXX+FCcuzChNC6obEhMcilTDWVISrq2KR3xqU9dvPOpSwyDJS8CsBwt2Jv3owEfGqkf2gpGCcT/tN0yh55LUEXpx7BvW2wbeFH6MV2Gczn6HUgWtAJyn4IR4P+2LlOeFz3hnzcFPElz6VMKpF4lJXr3oQopfQuES+5CJQ8xEnEZwCEVqZx7rTpaOrAGoUFV/nnHoYU/V8ITDDma///6640AAAAgTMHrg/VMJWzlyTT/rN+L4mSvr482phlZvi7z3BPVxjxoW2C6pgO+yDuNty1oT3EB9b6pLwqBqMosA1SNr4uLlmLAkouOudRvDOcpH+FQsfrcvBr6Z3WoeRzxA/a7rs7051ZqO17HzWKugFLboyIA3lZXCiUxmCh2c/iRpvhkX6lpap2wWAh+J1UchNLbcedx/f5RNbquXWI5hs6Czuo+70Ts9Yh5WuiTf/6L4AAFwaAqgEJgLAABwsBAAEjAwEBBV0AAIAADIENCgFWho5WAAA=");

    [Fact]
    public void Truncated_zip_is_rejected_not_thrown()
    {
        var data = Zips.TexTools();
        Assert.Equal(PackageKind.Rejected, Inspect(data[..(data.Length / 2)]).Kind);
    }

    [Theory]
    [InlineData("mod.pmp", true)]
    [InlineData("Mod.TTMP2", true)]
    [InlineData("pack.7z", true)]
    [InlineData("mod.pmp.crdownload", false)]
    [InlineData("mod.part", false)]
    [InlineData("readme.txt", false)]
    public void Candidate_files_skip_partials(string name, bool expected)
        => Assert.Equal(expected, PackageInspector.IsCandidate(name));
}

public sealed class PenumbraIoConfigTests
{
    private static ExternalWatcherState Parse(string json) => PenumbraIoConfig.Parse(new MemoryStream(Encoding.UTF8.GetBytes(json)));

    [Fact]
    public void Missing_section_or_keys_mean_penumbra_defaults_off()
    {
        Assert.False(Parse("""{ "Version": 100 }""").WatchEnabled);
        var s = Parse("""{ "Watcher": { "WatchDirectory": "C:\\Downloads" } }""");
        Assert.Equal((false, false, @"C:\Downloads"), (s.WatchEnabled, s.AutoImportEnabled, s.Folder));
        Assert.False(PenumbraIoConfig.Read(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "io.json")).WatchEnabled);
    }

    [Fact]
    public void Enabled_auto_import_is_reported()
    {
        var s = Parse("""{ "Watcher": { "WatchDirectory": "C:\\Downloads", "EnableDirectoryWatch": true, "EnableAutomaticModImport": true } }""");
        Assert.Equal((true, true), (s.WatchEnabled, s.AutoImportEnabled));
    }
}

public sealed class DownloadWatcherTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-downloads-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal sealed class MemoryHistory : IImportHistoryStore, ISettingsStore
    {
        private readonly List<ImportRecord> rows = [];
        private readonly Dictionary<string, string> settings = [];
        private long next = 1;

        public Task<ImportRecord> GetOrAddAsync(string path, long size, DateTimeOffset lastWrite, bool baseline, CancellationToken ct = default)
        {
            lock (rows)
            {
                var r = rows.FirstOrDefault(x => x.SourcePath == path && x.Size == size && x.LastWrite == lastWrite);
                if (r is null)
                    rows.Add(r = new ImportRecord(next++, path, Path.GetFileName(path), size, lastWrite, null, null, null, [], ImportState.Detected, null, baseline, DateTimeOffset.Now, DateTimeOffset.Now));
                return Task.FromResult(r);
            }
        }

        public Task SaveInspectionAsync(long id, string? sha256, InspectionResult result, ImportState state, string? message, CancellationToken ct = default)
            => Update(id, r => r with { Sha256 = sha256, Kind = result.Kind, Info = result.Info, Nested = result.Nested, State = state, Message = message ?? result.Problem });

        public Task SetStateAsync(long id, ImportState state, string? message, ModId? installedMod = null, string? chosenEntry = null, CancellationToken ct = default)
            => Update(id, r => r with { State = state, Message = message });

        public Task<IReadOnlyList<ImportRecord>> GetRecentAsync(int limit = 500, CancellationToken ct = default)
        {
            lock (rows) return Task.FromResult<IReadOnlyList<ImportRecord>>(rows.ToList());
        }

        public Task<IReadOnlyList<ImportRecord>> FindByHashAsync(string sha256, long exceptId, CancellationToken ct = default)
        {
            lock (rows)
                return Task.FromResult<IReadOnlyList<ImportRecord>>(rows.Where(r => r.Sha256 == sha256 && r.Id != exceptId && r.State is ImportState.Installed or ImportState.Ignored).ToList());
        }

        public Task<bool> HasSeenFolderAsync(string folder, CancellationToken ct = default) => Task.FromResult(false);
        public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult(settings.GetValueOrDefault(key));

        public Task SetAsync(string key, string value, CancellationToken ct = default)
        {
            settings[key] = value;
            return Task.CompletedTask;
        }

        private Task Update(long id, Func<ImportRecord, ImportRecord> f)
        {
            lock (rows)
            {
                var i = rows.FindIndex(r => r.Id == id);
                rows[i] = f(rows[i]);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class NoExternal : IExternalImportWatcher
    {
        public ExternalWatcherState Read() => new("Penumbra", false, false, null, null);
    }

    private (DownloadWatcher Watcher, MemoryHistory History) Create()
    {
        var history = new MemoryHistory();
        return (new DownloadWatcher(history, history, new NoExternal(), () => dir.FullName, settle: TimeSpan.Zero, reconcileEvery: TimeSpan.FromHours(1)), history);
    }

    private async Task Settle(DownloadWatcher w)
    {
        w.Reconcile();
        await w.TickAsync(Ct); // first sighting
        await w.TickAsync(Ct); // unchanged → processed
    }

    [Fact]
    public async Task Existing_files_are_baseline_and_new_ones_are_not_and_nothing_is_modified()
    {
        var old = Path.Combine(dir.FullName, "old.pmp");
        File.WriteAllBytes(old, Zips.PenumbraV4("Old"));
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-2));
        File.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-2));
        File.WriteAllText(Path.Combine(dir.FullName, "notes.txt"), "not a candidate");

        var (w, _) = Create();
        using var _ = w;
        await w.StartAsync(Ct);
        Assert.Equal(dir.FullName, Path.TrimEndingDirectorySeparator(Assert.Single(w.Folders).Path));
        await Settle(w);

        await FileClock.WaitUntilPastAsync(w.Folders[0].AddedAt, Ct);
        var fresh = Path.Combine(dir.FullName, "new.ttmp2");
        await File.WriteAllBytesAsync(fresh, Zips.TexTools(), Ct);
        await Settle(w);

        var records = w.Records.ToDictionary(r => r.FileName);
        Assert.Equal(2, records.Count);
        Assert.True(records["old.pmp"].Baseline);
        Assert.False(records["new.ttmp2"].Baseline);
        Assert.Equal(ImportState.Ready, records["new.ttmp2"].State);
        Assert.Equal("[MA]Cowkini", records["new.ttmp2"].Info!.Name);
        Assert.Equal(64, records["new.ttmp2"].Sha256!.Length);
        Assert.Equal(3, Directory.GetFiles(dir.FullName).Length); // nothing moved or deleted
    }

    [Fact]
    public async Task Files_refused_for_compressing_well_are_checked_again_and_wait_for_the_user()
    {
        var (first, history) = Create();
        using (first)
        {
            await first.StartAsync(Ct);
            await FileClock.WaitUntilPastAsync(first.Folders[0].AddedAt, Ct);
            foreach (var name in new[] { "Fine", "Other", "Gone" })
                await File.WriteAllBytesAsync(Path.Combine(dir.FullName, name + ".pmp"), Zips.PenumbraV4(name), Ct);
            await Settle(first);
            foreach (var r in first.Records)
                await history.SaveInspectionAsync(r.Id, r.Sha256, new InspectionResult(PackageKind.Rejected, null, [], null), ImportState.NotImportable,
                    r.FileName == "Other.pmp" ? "Damaged or incomplete archive: x" : "Suspicious compression ratio for \"a.tex\" (900:1).", Ct);
        }

        File.Delete(Path.Combine(dir.FullName, "Gone.pmp"));
        using var again = new DownloadWatcher(history, history, new NoExternal(), () => dir.FullName, settle: TimeSpan.Zero, reconcileEvery: TimeSpan.FromHours(1));
        await again.StartAsync(Ct);
        await Settle(again);
        var records = again.Records.ToDictionary(r => r.FileName);
        Assert.Equal((ImportState.Ready, DownloadWatcher.RecheckedNote), (records["Fine.pmp"].State, records["Fine.pmp"].Message));
        Assert.Equal(ImportState.NotImportable, records["Other.pmp"].State);
        Assert.Equal(ImportState.NotImportable, records["Gone.pmp"].State);
    }

    [Fact]
    public async Task Partial_downloads_and_files_still_being_written_wait()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows(), "File share locks are advisory outside Windows; the plugin only runs on Windows/Wine.");
        var (w, _) = Create();
        using var _ = w;
        await w.StartAsync(Ct);

        var part = Path.Combine(dir.FullName, "mod.pmp.crdownload");
        await File.WriteAllBytesAsync(part, Zips.PenumbraV4(), Ct);
        await Settle(w);
        Assert.Empty(w.Records);

        var final = Path.Combine(dir.FullName, "mod.pmp");
        await using (var writer = new FileStream(final, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            await writer.WriteAsync(Zips.PenumbraV4(), Ct);
            await writer.FlushAsync(Ct);
            await Settle(w);
            Assert.Empty(w.Records); // still open for writing
        }

        await Settle(w);
        Assert.Equal(ImportState.Ready, Assert.Single(w.Records).State);
    }

    [Fact]
    public async Task Containers_need_a_choice_and_ignore_round_trips()
    {
        var (w, _) = Create();
        using var _ = w;
        await w.StartAsync(Ct);
        await File.WriteAllBytesAsync(Path.Combine(dir.FullName, "visor.zip"), Zips.Make(("a.pmp", Zips.PenumbraV4("A")), ("b.pmp", Zips.PenumbraV4("B"))), Ct);
        await Settle(w);

        var rec = Assert.Single(w.Records);
        Assert.Equal(ImportState.Ready, rec.State); // archives of packages are imported whole
        await w.SetIgnoredAsync(rec.Id, true, Ct);
        Assert.Equal(ImportState.Ignored, Assert.Single(w.Records).State);
        await w.SetIgnoredAsync(rec.Id, false, Ct);
        Assert.Equal(ImportState.Ready, Assert.Single(w.Records).State);
    }

    [Fact]
    public async Task Same_content_as_an_ignored_file_is_recognised_by_hash()
    {
        var (w, _) = Create();
        using var _ = w;
        await w.StartAsync(Ct);
        await File.WriteAllBytesAsync(Path.Combine(dir.FullName, "a.ttmp2"), Zips.TexTools(), Ct);
        await Settle(w);
        await w.SetIgnoredAsync(w.Records.Single().Id, true, Ct);

        await File.WriteAllBytesAsync(Path.Combine(dir.FullName, "a (1).ttmp2"), Zips.TexTools(), Ct);
        await Settle(w);

        var copy = w.Records.Single(r => r.FileName == "a (1).ttmp2");
        Assert.Equal(ImportState.AlreadyImported, copy.State);
        Assert.Contains("which you ignored", copy.Message);
    }

    public void Dispose()
    {
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}
