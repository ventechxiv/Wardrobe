using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Library;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Contracts.Priority;
using Wardrobe.Contracts.Profiles;
using Wardrobe.Core.Library;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Priority;
using Wardrobe.Core.Profiles;

namespace Wardrobe.Core.Tests;

internal sealed class MemoryProfiles : IProfileStore
{
    public readonly List<CharacterProfile> All = [];
    private long next = 1;

    public Task<IReadOnlyList<CharacterProfile>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CharacterProfile>>(All.ToList());

    public Task<long> SaveAsync(CharacterProfile p, CancellationToken ct = default)
    {
        var x = p.Id == 0 ? p with { Id = next++ } : p;
        All.RemoveAll(o => o.Id == x.Id);
        All.Add(x);
        return Task.FromResult(x.Id);
    }

    public Task DeleteAsync(long id, CancellationToken ct = default)
    {
        All.RemoveAll(o => o.Id == id);
        return Task.CompletedTask;
    }
}

internal sealed class FixedCharacter(CurrentCharacter? who) : ICurrentCharacterSource
{
    public CurrentCharacter? Who = who;
    public Task<CurrentCharacter?> GetAsync(CancellationToken ct = default) => Task.FromResult(Who);
}

internal sealed class MemoryOutfitStore : IOutfitStore
{
    private List<Outfit> all = [];
    private long next = 1;

    public Task<IReadOnlyList<Outfit>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Outfit>>(all.ToList());

    public Task<long> SaveAsync(Outfit outfit, CancellationToken ct = default)
    {
        var o = outfit.Id == 0 ? outfit with { Id = next++ } : outfit with { Favourite = all.Any(x => x.Id == outfit.Id && x.Favourite) };
        all.RemoveAll(x => x.Id == o.Id);
        all.Add(o);
        return Task.FromResult(o.Id);
    }

    public Task SetFavouriteAsync(long id, bool favourite, CancellationToken ct = default)
    {
        all = all.Select(o => o.Id == id ? o with { Favourite = favourite } : o).ToList();
        return Task.CompletedTask;
    }

    public Task DeleteAsync(long id, CancellationToken ct = default)
    {
        all.RemoveAll(x => x.Id == id);
        return Task.CompletedTask;
    }
}

public sealed class ProfileTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly CurrentCharacter Me = new(42, "Miqo Te", "Lich");

    [Fact]
    public void Body_fit_compares_body_tags_only()
    {
        Assert.Equal(BodyFit.Fits, ProfileService.Fit("body:bibo+", ["body:bibo+", "favourite"]).Fit);
        Assert.Equal(BodyFit.OtherBody, ProfileService.Fit("body:bibo+", ["body:tbse"]).Fit);
        Assert.Equal(BodyFit.Unknown, ProfileService.Fit("body:bibo+", ["feature:scales"]).Fit); // not made for a body
        Assert.Equal(BodyFit.Unknown, ProfileService.Fit(null, ["body:tbse"]).Fit); // profile without a body
        Assert.Contains("tbse", ProfileService.Fit("body:bibo+", ["body:tbse"]).Describe());
    }

    private sealed record Rig(FakeEngine Engine, ModLibraryService Library, CategoryIndex Index, LibrarySyncService Sync, ProfileService Profiles,
        MemoryProfiles Store, FixedCharacter Character) : IDisposable
    {
        public void Dispose()
        {
            Index.Dispose();
            Sync.Dispose();
            Library.Dispose();
        }
    }

    private static ModAnalysis Tagged(string mod, params string[] tags)
        => new(new ModId(mod), "fp", new ModContents(new ModId(mod), "x", 4, []), new Dictionary<string, GameResource>(),
            [new CategoryClaim("clothing/tops", 0.95, true, 1, "A:resources", ["e"])], [],
            tags.Select(t => new DerivedTag(t, 0.8, "B:metadata", ["name"])).ToList());

    private static async Task<Rig> Create(CurrentCharacter? who = null)
    {
        var engine = new FakeEngine();
        foreach (var m in new[] { "BiboTop", "TbseTop", "Plain" })
            engine.InstalledMods[new ModId(m)] = m;
        var coll = engine.LocalCollection!.Id;
        await engine.SetEnabledAsync(coll, new ModId("BiboTop"), true, Ct);
        await engine.SetEnabledAsync(coll, new ModId("Plain"), true, Ct);
        var store = new RecordingStore();
        await store.SaveAnalysesAsync([Tagged("BiboTop", "body:bibo+"), Tagged("TbseTop", "body:tbse"), Tagged("Plain")], Ct);
        var lib = new ModLibraryService(engine);
        await lib.RefreshAsync(Ct);
        var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, store));
        var index = new CategoryIndex(store, sync);
        await index.ReloadAsync(Ct);
        var profiles = new MemoryProfiles();
        var character = new FixedCharacter(who ?? Me);
        return new Rig(engine, lib, index, sync, new ProfileService(profiles, character, lib, index), profiles, character);
    }

    [Fact]
    public async Task Draft_from_current_character_and_automatic_activation()
    {
        using var rig = await Create();
        var draft = await rig.Profiles.DraftFromCurrentAsync(Ct);
        Assert.Equal(("Miqo Te @ Lich", 42UL, "body:bibo+"), (draft.Name, draft.ContentId!.Value, draft.BodyFramework));
        Assert.Equal(rig.Engine.LocalCollection!.Id.Value, draft.CollectionId);

        var id = await rig.Profiles.SaveAsync(draft, Ct);
        Assert.Equal(id, rig.Profiles.Active!.Id);
        Assert.False(rig.Profiles.IsManual);

        Assert.Equal(BodyFit.Fits, rig.Profiles.FitOf(new ModId("BiboTop")).Fit);
        Assert.Equal(BodyFit.OtherBody, rig.Profiles.FitOf(new ModId("TbseTop")).Fit);
        Assert.Equal(BodyFit.Unknown, rig.Profiles.FitOf(new ModId("Plain")).Fit);

        rig.Character.Who = new CurrentCharacter(7, "Alt", null);
        await rig.Profiles.ReloadAsync(Ct);
        Assert.Null(rig.Profiles.Active); // another character: no profile until chosen
        rig.Profiles.Choose(id);
        Assert.True(rig.Profiles.IsManual);
        Assert.Equal(id, rig.Profiles.Active!.Id);
    }

    [Fact]
    public async Task Warns_when_penumbra_uses_another_collection()
    {
        using var rig = await Create();
        var draft = await rig.Profiles.DraftFromCurrentAsync(Ct);
        await rig.Profiles.SaveAsync(draft, Ct);
        Assert.Null(rig.Profiles.CollectionWarning());

        await rig.Profiles.SaveAsync(rig.Profiles.Active! with { CollectionId = Guid.NewGuid(), CollectionName = "Gpose" }, Ct);
        Assert.Contains("Gpose", rig.Profiles.CollectionWarning());
    }

    [Fact]
    public async Task Ungrouping_keeps_the_star_of_this_characters_card_when_another_characters_variant_is_starred()
    {
        using var rig = await Create();
        await rig.Profiles.SaveAsync(await rig.Profiles.DraftFromCurrentAsync(Ct), Ct);
        var other = await rig.Profiles.SaveAsync(new CharacterProfile(0, "Alt", 7, "Alt", null, null, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now), Ct);
        var service = new OutfitService(rig.Engine, rig.Library, rig.Index, new MemoryOutfitStore(), null, null, rig.Profiles);
        await service.SaveAsync(0, "Shared", [new ModId("Plain")], null, null, Ct);
        await service.SaveAsync(0, "Theirs", [new ModId("Plain")], null, null, Ct, other);
        var shared = service.Outfits.Single(o => o.Name == "Shared");
        var theirs = service.Outfits.Single(o => o.Name == "Theirs");
        await service.SetFavouriteAsync(theirs.Id, true, Ct);

        var families = new OutfitFamilies(new OutfitFamilyTests.MemorySettings());
        var family = await families.AddAsync(shared, [theirs.Id]);
        Assert.Equal(["Shared"], service.VisibleOutfits().Select(o => o.Name));
        await FamilyStars.SetAsync(families, service, family, service.VisibleOutfits(), on: true);
        await FamilyStars.UngroupAsync(families, service, families.All[0]);
        Assert.Equal(["Shared", "Theirs"], service.Outfits.Where(o => o.Favourite).Select(o => o.Name).Order());

        // The same when the card's only outfit is taken out of the family.
        await service.SetFavouriteAsync(shared.Id, false, Ct);
        family = await families.AddAsync(shared, [theirs.Id]);
        await FamilyStars.SetAsync(families, service, family, service.VisibleOutfits(), on: true);
        await FamilyStars.MakeStandaloneAsync(families, service, shared.Id);
        Assert.Equal([theirs.Id], Assert.Single(families.All).Variants);
        Assert.True(Assert.Single(service.VisibleOutfits()).Favourite);
    }

    [Fact]
    public async Task Outfits_are_filtered_by_profile_and_warn_about_other_bodies()
    {
        using var rig = await Create();
        var mine = await rig.Profiles.SaveAsync(await rig.Profiles.DraftFromCurrentAsync(Ct), Ct);
        var other = await rig.Profiles.SaveAsync(new CharacterProfile(0, "Alt", 7, "Alt", null, null, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now), Ct);
        var service = new OutfitService(rig.Engine, rig.Library, rig.Index, new MemoryOutfitStore(), null, null, rig.Profiles);

        await service.SaveAsync(0, "Shared", [new ModId("Plain")], null, null, Ct);
        await service.SaveAsync(0, "Mine", [new ModId("TbseTop")], null, null, Ct, mine);
        await service.SaveAsync(0, "Theirs", [new ModId("Plain")], null, null, Ct, other);

        Assert.Equal(["Mine", "Shared"], service.VisibleOutfits().Select(o => o.Name).Order());
        var plan = await service.PlanAsync(service.Outfits.Single(o => o.Name == "Mine"), Ct);
        Assert.Contains(plan.Warnings!, w => w.Contains("TbseTop") && w.Contains("tbse"));
        var theirs = await service.PlanAsync(service.Outfits.Single(o => o.Name == "Theirs"), Ct);
        Assert.Contains(theirs.Warnings!, w => w.Contains("profile 'Alt'"));

        // Body-fit and profile notes are shown, but never stop Wear This or automation.
        Assert.Empty(service.AttentionFor(plan));
        Assert.Empty(service.AttentionFor(theirs));
    }
}

public sealed class OutfitSmartPriorityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Applying_an_outfit_makes_its_mods_win_and_undo_puts_priorities_back()
    {
        var engine = new FakeEngine
        {
            Caps = new EngineCapabilitySetBuilder()
                .Supported(EngineCapability.EnumerateMods).Supported(EngineCapability.ReadModSettings)
                .Supported(EngineCapability.SetModEnabled).Supported(EngineCapability.SetModOptions)
                .Supported(EngineCapability.SetModPriority).Supported(EngineCapability.ReadCollectionAssignments).Build(),
        };
        var coll = engine.LocalCollection!.Id;
        var priorityStore = new MemoryPriorityStore();
        // Skirt and Boots share a file (inside the outfit: ignored). Rival (not clothing, so it stays on) also changes the skirt.
        foreach (var (id, paths) in new[] { ("Skirt", new[] { Fixtures.Dwn, Fixtures.Top }), ("Boots", new[] { Fixtures.Top, Fixtures.Unrelated }), ("Rival", new[] { Fixtures.Dwn }) })
        {
            engine.InstalledMods[new ModId(id)] = id;
            engine.Contents[new ModId(id)] = priorityStore.Stored[new ModId(id)] = Fixtures.Contents(id, paths);
        }

        engine.SettingsStore[(coll, new ModId("Rival"))] = Fixtures.On(10);
        engine.SettingsStore[(coll, new ModId("Boots"))] = Fixtures.Off(3);

        var store = new RecordingStore();
        await store.SaveAnalysesAsync(
        [
            new ModAnalysis(new ModId("Skirt"), "fp", new ModContents(new ModId("Skirt"), "x", 4, []), new Dictionary<string, GameResource>(),
                [new CategoryClaim("clothing/bottoms/skirts", 0.95, true, 1, "A:resources", ["e"])], []),
            new ModAnalysis(new ModId("Boots"), "fp", new ModContents(new ModId("Boots"), "x", 4, []), new Dictionary<string, GameResource>(),
                [new CategoryClaim("clothing/shoes/boots", 0.95, true, 1, "A:resources", ["e"])], []),
            new ModAnalysis(new ModId("Rival"), "fp", new ModContents(new ModId("Rival"), "x", 4, []), new Dictionary<string, GameResource>(),
                [new CategoryClaim("appearance/skin", 0.95, true, 1, "A:resources", ["e"])], []),
        ], Ct);
        using var lib = new ModLibraryService(engine);
        await lib.RefreshAsync(Ct);
        using var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, store));
        using var index = new CategoryIndex(store, sync);
        await index.ReloadAsync(Ct);
        var priority = new SmartPriorityService(engine, lib, priorityStore, priorityStore, TimeSpan.Zero);
        var outfits = new OutfitService(engine, lib, index, new MemoryOutfitStore(), null, priority);

        var outfit = new Outfit(0, "Look",
            [new OutfitMod(new ModId("Skirt"), "Skirt", Fixtures.NoOptions), new OutfitMod(new ModId("Boots"), "Boots", Fixtures.NoOptions)],
            OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now);
        var plan = await outfits.PlanAsync(outfit, Ct);
        var applied = await outfits.ApplyAsync(plan, new HashSet<ModId>(), Ct);

        Assert.Empty(applied.Problems);
        Assert.Equal(11, engine.SettingsStore[(coll, new ModId("Skirt"))].Priority); // beats Rival
        Assert.Equal(3, engine.SettingsStore[(coll, new ModId("Boots"))].Priority);  // only shares with Skirt: untouched
        Assert.Equal(10, engine.SettingsStore[(coll, new ModId("Rival"))].Priority);
        Assert.True(engine.SettingsStore[(coll, new ModId("Rival"))].Enabled);
        Assert.Single(outfits.LastApply!.Raises!);

        var undone = await outfits.UndoAsync(Ct);
        Assert.Empty(undone.Problems);
        Assert.Equal((false, 0), (engine.SettingsStore[(coll, new ModId("Skirt"))].Enabled, engine.SettingsStore[(coll, new ModId("Skirt"))].Priority));
        Assert.False(engine.SettingsStore[(coll, new ModId("Boots"))].Enabled);
    }

    /// <summary>Skirt (off) and Cover (on, same file) in a collection, with Smart Priority and without history.</summary>
    private static async Task<(FakeEngine Engine, OutfitService Outfits, ModLibraryService Lib, LibrarySyncService Sync, CategoryIndex Index, CollectionId Coll)> Ranked()
    {
        var engine = new FakeEngine
        {
            Caps = new EngineCapabilitySetBuilder()
                .Supported(EngineCapability.EnumerateMods).Supported(EngineCapability.ReadModSettings).Supported(EngineCapability.SetModEnabled)
                .Supported(EngineCapability.SetModPriority).Supported(EngineCapability.SetModOptions).Supported(EngineCapability.ReadCollectionAssignments).Build(),
        };
        var coll = engine.LocalCollection!.Id;
        var priorityStore = new MemoryPriorityStore();
        foreach (var id in new[] { "Skirt", "Cover" })
        {
            engine.InstalledMods[new ModId(id)] = id;
            engine.Contents[new ModId(id)] = priorityStore.Stored[new ModId(id)] = Fixtures.Contents(id, [Fixtures.Dwn]);
        }

        engine.SettingsStore[(coll, new ModId("Cover"))] = Fixtures.On(4);
        var store = new RecordingStore();
        var lib = new ModLibraryService(engine);
        await lib.RefreshAsync(Ct);
        var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, store));
        var index = new CategoryIndex(store, sync);
        var priority = new SmartPriorityService(engine, lib, priorityStore, priorityStore, TimeSpan.Zero);
        await priority.SaveSettingsAsync(priority.Settings with { RecordHistory = false }, Ct);
        return (engine, new OutfitService(engine, lib, index, new MemoryOutfitStore(), null, priority), lib, sync, index, coll);
    }

    private static Outfit Look(string mod, LookParts? parts = null) => new(0, mod, [new OutfitMod(new ModId(mod), mod, Fixtures.NoOptions)],
        OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now,
        Snapshot: parts is { } p ? new OutfitSnapshot(CaptureMode.CompleteOutfit, p, null, [], null) : null);

    [Fact]
    public async Task An_outfit_that_leaves_mods_off_never_turns_one_on_while_ranking()
    {
        var (engine, outfits, lib, sync, index, coll) = await Ranked();
        using var _ = lib;
        using var __ = sync;
        using var ___ = index;
        await outfits.ApplyAsync(await outfits.PlanAsync(Look("Skirt", LookParts.ModOptions), Ct), new HashSet<ModId>(), Ct);
        Assert.False(engine.SettingsStore.TryGetValue((coll, new ModId("Skirt")), out var s) && s.Enabled);
    }

    [Fact]
    public async Task An_outfit_covered_by_a_mod_it_does_not_switch_off_still_needs_wearing()
    {
        var (engine, outfits, lib, sync, index, coll) = await Ranked();
        using var _ = lib;
        using var __ = sync;
        using var ___ = index;
        async Task<bool> Worn() => await outfits.FullyAppliedAsync(await outfits.PlanAsync(Look("Skirt"), Ct), Ct);
        Assert.False(await Worn());
        await outfits.ApplyAsync(await outfits.PlanAsync(Look("Skirt"), Ct), new HashSet<ModId>(), Ct);
        Assert.True(await Worn());

        await engine.SetPriorityAsync(coll, new ModId("Cover"), 9, Ct);
        await lib.RefreshAsync(Ct);
        var plan = await outfits.PlanAsync(Look("Skirt"), Ct);
        Assert.Empty(plan.Changes);
        Assert.False(await Worn());
        Assert.Equal(5, engine.SettingsStore[(coll, new ModId("Skirt"))].Priority); // only looked
        await outfits.ApplyAsync(plan, new HashSet<ModId>(), Ct);
        Assert.True(await Worn());
    }

    [Fact]
    public async Task Undoing_outfits_puts_raised_priorities_back_without_history_and_after_a_later_outfit()
    {
        var (engine, outfits, lib, sync, index, coll) = await Ranked();
        using var _ = lib;
        using var __ = sync;
        using var ___ = index;
        var skirt = (coll, new ModId("Skirt"));
        await outfits.ApplyAsync(await outfits.PlanAsync(Look("Skirt"), Ct), new HashSet<ModId>(), Ct);
        Assert.Equal(5, engine.SettingsStore[skirt].Priority);
        var first = outfits.LastApply!;
        await engine.SetEnabledAsync(coll, new ModId("Skirt"), false, Ct); // a later outfit switched it off
        var second = first with { Before = [(new ModId("Skirt"), true, Fixtures.NoOptions)], Raises = null };

        var back = await outfits.RestoreAsync(UndoRecords.Merge(first, second), Ct);
        Assert.Empty(back.Problems);
        Assert.Equal((false, 0), (engine.SettingsStore[skirt].Enabled, engine.SettingsStore[skirt].Priority));
        Assert.Null(outfits.LastApply); // nothing of the last outfit is left to undo
    }

    [Fact]
    public void Merged_records_know_one_way_back_per_priority()
    {
        var c = new CollectionInfo(new CollectionId(Guid.NewGuid()), "c");
        ModId a = new("A"), b = new("B");
        PriorityRaise Raise(ModId m, int from, int to) => new(m, m.Directory, c, from, to, true, false, []);
        var first = new UndoRecord("1", c, [], null, DateTimeOffset.Now, Raises: [Raise(a, 0, 5)], PrioritiesBefore: [(b, 1)]);
        var second = new UndoRecord("2", c, [], null, DateTimeOffset.Now, Raises: [Raise(b, 9, 12)], PrioritiesBefore: [(a, 5)]);
        var merged = UndoRecords.Merge(first, second);
        Assert.Equal(a, Assert.Single(merged.Raises!).Mod); // back to 5, then lowered to 0
        Assert.Equal([(b, 1), (a, 5)], merged.PrioritiesBefore!);
    }

    [Theory]
    [InlineData(5, 0)] // still Wardrobe's raise: back to before it
    [InlineData(7, 7)] // the user chose 7 in between: kept
    public async Task Restoring_past_a_raise_and_a_set_priority_keeps_what_the_user_chose(int between, int expected)
    {
        var (engine, outfits, lib, sync, index, coll) = await Ranked();
        using var _1 = lib;
        using var _2 = sync;
        using var _3 = index;
        ModId skirt = new("Skirt");
        await outfits.ApplyAsync(await outfits.PlanAsync(Look("Skirt"), Ct), new HashSet<ModId>(), Ct);
        var first = outfits.LastApply!;
        var second = first with { Before = [(skirt, true, Fixtures.NoOptions)], Raises = null, PrioritiesBefore = [(skirt, between)] };
        await engine.SetPriorityAsync(coll, skirt, 20, Ct); // the second outfit's own priority
        await outfits.RestoreAsync(UndoRecords.Merge(first, second), Ct);
        Assert.Equal(expected, engine.SettingsStore[(coll, skirt)].Priority);
    }

    [Fact]
    public async Task An_outfit_refused_because_settings_cannot_be_read_is_not_worn()
    {
        var (engine, outfits, lib, sync, index, _) = await Ranked();
        using var _1 = lib;
        using var _2 = sync;
        using var _3 = index;
        var plan = await outfits.PlanAsync(Look("Skirt"), Ct);
        engine.FailSettings = true;
        Assert.False((await outfits.ApplyAsync(plan, new HashSet<ModId>(), Ct)).Worn);
        Assert.Null(outfits.LastApply);
    }

    [Fact]
    public void Merged_records_keep_following_a_parent_and_never_mix_collections()
    {
        var c = new CollectionInfo(new CollectionId(Guid.NewGuid()), "c");
        ModId a = new("A");
        var raised = new UndoRecord("1", c, [], "first", DateTimeOffset.Now, Raises: [new PriorityRaise(a, "A", c, 0, 5, true, true, [])]);
        var set = new UndoRecord("2", c, [(a, true, Fixtures.NoOptions)], "second", DateTimeOffset.Now, PrioritiesBefore: [(a, 5)]);
        Assert.True(Assert.Single(UndoRecords.Merge(raised, set).Raises!).WasInherited);

        var other = set with { Collection = new CollectionInfo(new CollectionId(Guid.NewGuid()), "other") };
        var merged = UndoRecords.Merge(raised, other);
        Assert.Equal((other.Collection, "first"), (merged.Collection, merged.GlamourerState));
        Assert.Null(merged.Raises);
    }

    [Fact]
    public async Task Switching_a_mod_is_refused_when_the_character_changed_collection_meanwhile()
    {
        var (engine, _, lib, sync, index, coll) = await Ranked();
        using var _1 = lib;
        using var _2 = sync;
        using var _3 = index;
        engine.LocalCollection = new CollectionInfo(new CollectionId(Guid.NewGuid()), "Alt");
        Assert.False((await lib.SetEnabledAsync(new ModId("Cover"), false, Ct)).IsSuccess);
        Assert.True(engine.SettingsStore[(coll, new ModId("Cover"))].Enabled);
        Assert.Equal("Alt", lib.Snapshot.Collection!.Name); // the next try acts on what is shown
    }

    [Fact]
    public void Planner_ignores_the_given_mods()
    {
        var c = Fixtures.Contents("C", [Fixtures.Top]);
        var others = new[] { new EnabledMod(new ModId("Mate"), "Mate", Fixtures.On(50), Fixtures.Contents("Mate", [Fixtures.Top])) };
        var request = new PlanRequest(new ModId("C"), "C", new CollectionInfo(new CollectionId(Guid.NewGuid()), "Self"), Fixtures.Off(0), c, others,
            new Dictionary<ModId, IReadOnlyList<ProtectionKind>>());

        Assert.Equal(51, SmartPriorityPlanner.Plan(request).NewPriority);
        Assert.Equal(PlanOutcome.NoConflicts, SmartPriorityPlanner.Plan(request with { Ignore = new HashSet<ModId> { new("Mate") } }).Outcome);
    }

    [Fact]
    public void Gear_slots_follow_model_codes()
    {
        Assert.Equal(GearSlot.Body, GearSlots.FromCode("top"));
        Assert.Equal(GearSlot.LeftRing, GearSlots.FromCode("ril"));
        Assert.Null(GearSlots.FromCode("b0001"));
        Assert.Equal(4, (byte)GearSlot.Body); // must match Glamourer.Api ApiEquipSlot
        Assert.Equal(14, (byte)GearSlot.LeftRing);
        _ = GameEntityKind.Item;
    }
}
