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
    private readonly List<Outfit> all = [];
    private long next = 1;

    public Task<IReadOnlyList<Outfit>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Outfit>>(all.ToList());

    public Task<long> SaveAsync(Outfit outfit, CancellationToken ct = default)
    {
        var o = outfit.Id == 0 ? outfit with { Id = next++ } : outfit;
        all.RemoveAll(x => x.Id == o.Id);
        all.Add(o);
        return Task.FromResult(o.Id);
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
        Assert.Single(outfits.LastApply!.PriorityTransactions!);

        var undone = await outfits.UndoAsync(Ct);
        Assert.Empty(undone.Problems);
        Assert.Equal((false, 0), (engine.SettingsStore[(coll, new ModId("Skirt"))].Enabled, engine.SettingsStore[(coll, new ModId("Skirt"))].Priority));
        Assert.False(engine.SettingsStore[(coll, new ModId("Boots"))].Enabled);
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
