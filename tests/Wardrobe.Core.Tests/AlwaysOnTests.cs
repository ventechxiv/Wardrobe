using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Contracts.Priority;
using Wardrobe.Core.Classification;
using Wardrobe.Core.Library;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Priority;

namespace Wardrobe.Core.Tests;

/// <summary>Mods marked "Always on": outfits never switch them off, change their settings or cover them.</summary>
public sealed class AlwaysOnTests
{
    private const string Face = "chara/human/c0801/obj/face/f0101/model/c0801f0101_fac.mdl";
    private const string OtherFace = "chara/human/c0801/obj/face/f0102/model/c0801f0102_fac.mdl";
    private static readonly ModId Fang = new("Fang"), Flaps = new("Flaps");
    private static readonly CollectionInfo Coll = new(new CollectionId(Guid.NewGuid()), "Self");
    private static readonly HashSet<ModId> Lock = [Fang];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ModRow Row(ModId id, bool on, int priority) => new(id, id.Directory, on, priority, false, true);

    private static OutfitMod Mod(ModId id, int? priority = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? options = null)
        => new(id, id.Directory, options ?? Fixtures.NoOptions, Priority: priority);

    private static Outfit Look(CaptureMode mode, LookParts parts, params OutfitMod[] mods)
        => new(1, "Everyday", mods, OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now,
            Snapshot: new OutfitSnapshot(mode, parts, null, [], "Self", AppearanceCategory.CompleteAppearance));

    private static readonly Dictionary<ModId, HashSet<string>> Paths = new() { [Fang] = [Face], [Flaps] = [Face, OtherFace] };

    private static OutfitPlan Plan(Outfit o, ModRow[] rows, IReadOnlySet<ModId>? alwaysOn, Dictionary<ModId, ModSettings>? settings = null)
        => OutfitPlanner.Plan(o, Coll, rows, settings ?? [], _ => ["appearance"], Paths, alwaysOn);

    [Fact]
    public void A_rival_in_the_outfit_goes_on_below_the_always_on_mod_which_stays_on()
    {
        var outfit = Look(CaptureMode.CompleteOutfit, LookParts.EnabledMods | LookParts.ModPriorities, Mod(Flaps, 5));
        ModRow[] rows = [Row(Fang, true, 3), Row(Flaps, false, 0)];

        Assert.Contains(Plan(outfit, rows, null).Changes, c => c.Mod == Fang && c.Kind == ChangeKind.Disable || c.Mod == Flaps && c.Priority == 5);

        var plan = Plan(outfit, rows, Lock);
        Assert.DoesNotContain(plan.Changes, c => c.Mod == Fang);
        Assert.Contains(plan.Changes, c => c.Mod == Flaps && c.Kind == ChangeKind.Enable);
        Assert.DoesNotContain(plan.Changes, c => c.Kind == ChangeKind.SetPriority && c.Priority >= 3);
        Assert.Equal(2, plan.Ceilings![Flaps]);
        Assert.Contains(plan.Warnings!, w => w.Contains("Flaps") && w.Contains("always-on"));
    }

    [Fact]
    public void A_rival_already_above_is_lowered_even_when_the_outfit_does_not_restore_priorities()
    {
        var plan = Plan(Look(CaptureMode.CompleteOutfit, LookParts.EnabledMods, Mod(Flaps)), [Row(Fang, true, 3), Row(Flaps, true, 5)], Lock);
        var change = Assert.Single(plan.Changes);
        Assert.Equal((Flaps, ChangeKind.SetPriority, 2), (change.Mod, change.Kind, change.Priority));
    }

    [Fact]
    public void A_full_collection_snapshot_leaves_it_on_and_switches_others_off()
    {
        var plan = Plan(Look(CaptureMode.FullCollection, LookParts.All), [Row(Fang, true, 3), Row(Flaps, true, 0)], Lock);
        Assert.Equal([Flaps], plan.Changes.Where(c => c.Kind == ChangeKind.Disable).Select(c => c.Mod));
    }

    [Fact]
    public void Its_own_settings_in_an_outfit_are_ignored_while_on_but_used_when_the_outfit_switches_it_on()
    {
        var saved = new Dictionary<string, IReadOnlyList<string>> { ["Peek"] = ["None"] };
        var outfit = Look(CaptureMode.CompleteOutfit, LookParts.All, Mod(Fang, 1, saved));
        var on = new Dictionary<ModId, ModSettings> { [Fang] = Fixtures.On(6) };
        Assert.Empty(Plan(outfit, [Row(Fang, true, 6)], Lock, on).Changes);
        Assert.True(OutfitGallery.IsApplied(Look(CaptureMode.CompleteOutfit, LookParts.EnabledMods | LookParts.ModOptions | LookParts.ModPriorities, Mod(Fang, 1, saved)), on, null, Lock));

        var off = new Dictionary<ModId, ModSettings> { [Fang] = Fixtures.Off(6) };
        Assert.Equal([ChangeKind.Enable, ChangeKind.SetOptions, ChangeKind.SetPriority],
            Plan(outfit, [Row(Fang, false, 6)], Lock, off).Changes.Select(c => c.Kind));
    }

    [Fact]
    public void Layered_always_on_mods_keep_their_order_and_the_top_one_sets_the_limit()
    {
        ModId blind = new("Blind"), nebula = new("Nebula"), eyes = new("Eyes");
        var paths = new Dictionary<ModId, HashSet<string>> { [blind] = [Face], [nebula] = [Face, OtherFace], [eyes] = [Face] };
        var outfit = Look(CaptureMode.CompleteOutfit, LookParts.EnabledMods, Mod(eyes));
        var on = new Dictionary<ModId, int> { [blind] = 10, [nebula] = 3 };
        Assert.Equal(9, OutfitPlanner.Ceilings(outfit, on, paths)[eyes]);
        paths[eyes].Add(OtherFace); // only Nebula has this file
        Assert.Equal(2, OutfitPlanner.Ceilings(outfit, on, paths)[eyes]);

        var plan = OutfitPlanner.Plan(outfit, Coll, [Row(blind, true, 10), Row(nebula, true, 3), Row(eyes, false, 0)], new Dictionary<ModId, ModSettings>(),
            _ => ["appearance"], paths, on.Keys.ToHashSet());
        Assert.Equal([(eyes, ChangeKind.Enable)], plan.Changes.Select(c => (c.Mod, c.Kind)));
    }

    [Theory]
    [InlineData("Plain", "Face")] // it covers the outfit's mod only with the option it has now
    [InlineData("Face", "Plain")]
    public async Task Its_own_options_decide_what_counts_as_worn(string savedOption, string currentOption)
    {
        var engine = new FakeEngine
        {
            Caps = new EngineCapabilitySetBuilder()
                .Supported(EngineCapability.EnumerateMods).Supported(EngineCapability.ReadModSettings)
                .Supported(EngineCapability.SetModEnabled).Supported(EngineCapability.SetModOptions)
                .Supported(EngineCapability.SetModPriority).Supported(EngineCapability.ReadCollectionAssignments).Build(),
        };
        static Dictionary<string, IReadOnlyList<string>> Style(string option) => new() { ["Style"] = [option] };
        var coll = engine.LocalCollection!.Id;
        var store = new MemoryPriorityStore();
        engine.InstalledMods[Fang] = "Fang";
        engine.InstalledMods[Flaps] = "Flaps";
        engine.Contents[Fang] = store.Stored[Fang] = Fixtures.Contents("Fang", [OtherFace], ("Style", "Plain", []), ("Style", "Face", [Face]));
        engine.Contents[Flaps] = store.Stored[Flaps] = Fixtures.Contents("Flaps", [Face]);
        engine.SettingsStore[(coll, Fang)] = Fixtures.On(6, Style(currentOption));
        engine.SettingsStore[(coll, Flaps)] = Fixtures.Off(0);
        await store.SetProtectionAsync(Fang, ProtectionKind.AlwaysOn, true, Ct);
        using var lib = new ModLibraryService(engine);
        await lib.RefreshAsync(Ct);
        var records = new RecordingStore();
        using var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, records));
        using var index = new CategoryIndex(records, sync);
        var outfits = new OutfitService(engine, lib, index, new MemoryOutfitStore(), null, new SmartPriorityService(engine, lib, store, store, TimeSpan.Zero));
        var outfit = Look(CaptureMode.CompleteOutfit, LookParts.EnabledMods | LookParts.ModPriorities | LookParts.ModOptions,
            Mod(Fang, 6, Style(savedOption)), Mod(Flaps, 10));

        Assert.False(await outfits.FullyAppliedAsync(await outfits.PlanAsync(outfit, Ct), Ct));
        await outfits.ApplyAsync(await outfits.PlanAsync(outfit, Ct), new HashSet<ModId>(), Ct);
        Assert.Equal(currentOption == "Face" ? 5 : 10, engine.SettingsStore[(coll, Flaps)].Priority);
        Assert.True(await outfits.FullyAppliedAsync(await outfits.PlanAsync(outfit, Ct), Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wearing_keeps_it_on_top_counts_as_worn_and_undo_leaves_it_alone(bool restoresPriorities)
    {
        var engine = new FakeEngine
        {
            Caps = new EngineCapabilitySetBuilder()
                .Supported(EngineCapability.EnumerateMods).Supported(EngineCapability.ReadModSettings)
                .Supported(EngineCapability.SetModEnabled).Supported(EngineCapability.SetModOptions)
                .Supported(EngineCapability.SetModPriority).Supported(EngineCapability.ReadCollectionAssignments).Build(),
        };
        var coll = engine.LocalCollection!.Id;
        var store = new MemoryPriorityStore();
        var rival = new ModId("Rival");
        foreach (var (id, paths) in new[] { (Fang, new[] { Face }), (Flaps, new[] { Face, Fixtures.Dwn }), (rival, new[] { Fixtures.Dwn }) })
        {
            engine.InstalledMods[id] = id.Directory;
            engine.Contents[id] = store.Stored[id] = Fixtures.Contents(id.Directory, paths);
        }

        engine.SettingsStore[(coll, Fang)] = Fixtures.On(6);
        engine.SettingsStore[(coll, Flaps)] = Fixtures.Off(0);
        engine.SettingsStore[(coll, rival)] = Fixtures.On(2);
        await store.SetProtectionAsync(Fang, ProtectionKind.AlwaysOn, true, Ct);

        using var lib = new ModLibraryService(engine);
        await lib.RefreshAsync(Ct);
        var records = new RecordingStore();
        using var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, records));
        using var index = new CategoryIndex(records, sync);
        var outfits = new OutfitService(engine, lib, index, new MemoryOutfitStore(), null, new SmartPriorityService(engine, lib, store, store, TimeSpan.Zero));

        // Without saved priorities Smart Priority still lifts the outfit's mod over an ordinary rival, but not over the always-on mod.
        var parts = restoresPriorities ? LookParts.EnabledMods | LookParts.ModPriorities : LookParts.EnabledMods;
        var outfit = Look(CaptureMode.CompleteOutfit, parts, Mod(Flaps, 9));
        var applied = await outfits.ApplyAsync(await outfits.PlanAsync(outfit, Ct), new HashSet<ModId> { rival }, Ct); // rival unticked: it stays on

        Assert.Empty(applied.Problems);
        var flaps = engine.SettingsStore[(coll, Flaps)];
        Assert.Equal((true, restoresPriorities ? 5 : 3), (flaps.Enabled, flaps.Priority));
        Assert.Equal((true, 6), (engine.SettingsStore[(coll, Fang)].Enabled, engine.SettingsStore[(coll, Fang)].Priority));
        Assert.Contains(outfit.Id, await outfits.AppliedAsync([outfit], Ct));

        // A record from before the mark that would switch the mod off.
        var old = outfits.LastApply! with { Before = [.. outfits.LastApply!.Before, (Fang, false, Fixtures.NoOptions)], PrioritiesBefore = [.. outfits.LastApply!.PrioritiesBefore ?? [], (Fang, 0)] };
        Assert.Empty((await outfits.RestoreAsync(old, Ct)).Problems);
        Assert.False(engine.SettingsStore[(coll, Flaps)].Enabled);
        Assert.Equal((true, 6), (engine.SettingsStore[(coll, Fang)].Enabled, engine.SettingsStore[(coll, Fang)].Priority));
    }
}
