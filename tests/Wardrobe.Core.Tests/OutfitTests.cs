using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Library;
using Wardrobe.Core.Outfits;

namespace Wardrobe.Core.Tests;

public sealed class OutfitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class MemoryOutfits : IOutfitStore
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

    internal sealed class FakeGlamourer : IGlamourerBridge
    {
        public string State = "LOOK-BEFORE";
        public bool FailState;
        public readonly List<string> Calls = [];
        /// <summary>Like the real bridge: false until the first refresh when <see cref="NeedsRefresh"/> is set.</summary>
        public bool NeedsRefresh;
        public bool IsAvailable => !NeedsRefresh;
        public string Status => NeedsRefresh ? "not probed yet" : "fake";

        public Task RefreshAsync(CancellationToken ct = default)
        {
            NeedsRefresh = false;
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<GlamourerDesign>> GetDesignsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<GlamourerDesign>>([]);

        public Task<(BridgeResult Result, string? State)> GetPlayerStateAsync(CancellationToken ct = default)
            => Task.FromResult((BridgeResult.Success, (string?)State));

        public Task<BridgeResult> ApplyDesignToPlayerAsync(Guid design, CancellationToken ct = default)
        {
            Calls.Add($"design {design}");
            State = "LOOK-DESIGN";
            return Task.FromResult(BridgeResult.Success);
        }

        public Task<BridgeResult> ApplyPlayerStateAsync(string state, CancellationToken ct = default)
        {
            if (FailState)
                return Task.FromResult(BridgeResult.Fail("refused"));
            Calls.Add($"state {state}");
            State = state;
            return Task.FromResult(BridgeResult.Success);
        }

        public event Action? AutomationReapplied;
        public void RaiseAutomation() => AutomationReapplied?.Invoke();

        public string StateJson = """{"FileVersion":1,"Equipment":{"Body":{"ItemId":5,"Stain":1,"Stain2":0,"Apply":true,"ApplyStain":true}},"Customize":{"Race":{"Value":1,"Apply":true}}}""";

        public Task<(BridgeResult Result, string? Json)> GetPlayerStateJsonAsync(CancellationToken ct = default)
            => Task.FromResult((BridgeResult.Success, (string?)StateJson));

        public Task<BridgeResult> ApplyPlayerStateJsonAsync(string json, CancellationToken ct = default)
        {
            Calls.Add($"json {json}");
            State = "LOOK-SNAPSHOT";
            return Task.FromResult(BridgeResult.Success);
        }

        public Dictionary<Guid, IReadOnlyList<GlamourerDesignMod>> DesignMods = [];
        public List<WornItem> Worn = [];

        public Task<(BridgeResult Result, IReadOnlyList<GlamourerDesignMod> Mods)> GetDesignModsAsync(Guid design, CancellationToken ct = default)
            => Task.FromResult((BridgeResult.Success, DesignMods.GetValueOrDefault(design) ?? (IReadOnlyList<GlamourerDesignMod>)[]));

        public Task<(BridgeResult Result, IReadOnlyList<WornItem> Items)> GetWornAsync(CancellationToken ct = default)
            => Task.FromResult((BridgeResult.Success, (IReadOnlyList<WornItem>)Worn.ToList()));

        public Task<BridgeResult> SetItemAsync(GearSlot slot, ulong itemId, CancellationToken ct = default)
        {
            Calls.Add($"item {slot} {itemId}");
            State = $"LOOK-ITEM-{itemId}";
            return Task.FromResult(BridgeResult.Success);
        }

        public Task<BridgeResult> SetItemAsync(GearSlot slot, ulong itemId, IReadOnlyList<byte> stains, CancellationToken ct = default)
            => SetItemAsync(slot, itemId, ct);
    }

    internal static ModAnalysis A(string mod, string category)
        => new(new ModId(mod), "fp", new ModContents(new ModId(mod), "x", 4, []), new Dictionary<string, GameResource>(),
            [new CategoryClaim(category, 0.95, true, 1, "A:resources", ["e"])], [], []);

    private sealed record Rig(FakeEngine Engine, ModLibraryService Library, CategoryIndex Index, OutfitService Service, FakeGlamourer Glamourer, LibrarySyncService Sync) : IDisposable
    {
        public CollectionId Coll => Engine.LocalCollection!.Id;

        public bool On(string mod) => Engine.SettingsStore.TryGetValue((Coll, new ModId(mod)), out var s) && s.Enabled;

        public void Dispose()
        {
            Index.Dispose();
            Sync.Dispose();
            Library.Dispose();
        }
    }

    /// <summary>Skirt and Boots (outfit), OldTop (clothing, on), Hair (appearance, on), Dance (animation, on).</summary>
    private static async Task<Rig> Create()
    {
        var engine = new FakeEngine
        {
            Caps = new EngineCapabilitySetBuilder()
                .Supported(EngineCapability.EnumerateMods).Supported(EngineCapability.ReadModSettings)
                .Supported(EngineCapability.SetModEnabled).Supported(EngineCapability.SetModOptions)
                .Supported(EngineCapability.ReadCollectionAssignments).Build(),
        };
        foreach (var m in new[] { "Skirt", "Boots", "OldTop", "Hair", "Dance" })
            engine.InstalledMods[new ModId(m)] = m;
        var coll = engine.LocalCollection!.Id;
        foreach (var m in new[] { "OldTop", "Hair", "Dance" })
            await engine.SetEnabledAsync(coll, new ModId(m), true, Ct);
        await engine.SetOptionsAsync(coll, new ModId("Skirt"), "Length", ["Short"], Ct);
        engine.SetEnabledCalls.Clear();
        engine.SetOptionsCalls.Clear();

        var store = new RecordingStore();
        await store.SaveAnalysesAsync([A("Skirt", "clothing/bottoms/skirts"), A("Boots", "clothing/shoes/boots"), A("OldTop", "clothing/tops"),
            A("Hair", "appearance/hair"), A("Dance", "animations/dancing")], Ct);
        var lib = new ModLibraryService(engine);
        await lib.RefreshAsync(Ct);
        var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, store));
        var index = new CategoryIndex(store, sync);
        await index.ReloadAsync(Ct);
        var glam = new FakeGlamourer();
        return new Rig(engine, lib, index, new OutfitService(engine, lib, index, new MemoryOutfits(), glam), glam, sync);
    }

    private static Outfit Outfit(Guid? design = null) => new(0, "Date night",
        [
            new OutfitMod(new ModId("Skirt"), "Skirt", new Dictionary<string, IReadOnlyList<string>> { ["Length"] = ["Long"] }),
            new OutfitMod(new ModId("Boots"), "Boots", new Dictionary<string, IReadOnlyList<string>>()),
            new OutfitMod(new ModId("Gone"), "Uninstalled mod", new Dictionary<string, IReadOnlyList<string>>()),
        ], OutfitPlanner.DefaultScope, design, design is null ? null : "Evening", null, DateTimeOffset.Now, DateTimeOffset.Now);

    [Fact]
    public async Task Plan_enables_outfit_mods_sets_options_and_offers_to_switch_off_only_clothing()
    {
        using var rig = await Create();
        var plan = await rig.Service.PlanAsync(Outfit(), Ct);

        Assert.Contains(plan.Changes, c => c is { Name: "Skirt", Kind: ChangeKind.Enable, Optional: false });
        Assert.Contains(plan.Changes, c => c is { Name: "Skirt", Kind: ChangeKind.SetOptions, Group: "Length" } && c.Options!.SequenceEqual(["Long"]));
        Assert.Contains(plan.Changes, c => c is { Name: "Boots", Kind: ChangeKind.Enable });
        var off = Assert.Single(plan.Changes, c => c.Kind == ChangeKind.Disable);
        Assert.Equal(("OldTop", true), (off.Name, off.Optional));
        Assert.DoesNotContain(plan.Changes, c => c.Name is "Hair" or "Dance");
        Assert.Equal("Uninstalled mod", Assert.Single(plan.Missing).Name);
        Assert.Empty(rig.Engine.SetEnabledCalls); // planning changes nothing
    }

    [Fact]
    public void Only_mods_that_change_the_same_files_as_the_outfit_are_switched_off()
    {
        static ModRow Row(string id, bool on) => new(new ModId(id), id, on, 0, false, true);
        var rows = new[] { Row("Skirt", false), Row("OtherSkirt", true), Row("Top", true), Row("SkinSharer", true), Row("NewMod", true), Row("Hair", true) };
        var categories = new Dictionary<string, string[]>
        {
            ["Skirt"] = ["clothing/bottoms/skirts"], ["OtherSkirt"] = ["clothing/bottoms/skirts"], ["Top"] = ["clothing/tops"],
            ["SkinSharer"] = ["clothing/tops"], ["NewMod"] = ["clothing/tops"], ["Hair"] = ["appearance/hair"],
        };
        const string skirtModel = "chara/equipment/e0001/model/c0201e0001_dwn.mdl";
        const string skin = "chara/human/c0201/obj/body/b0001/texture/c0201b0001_b_d.tex";
        var active = new Dictionary<ModId, HashSet<string>>
        {
            [new ModId("Skirt")] = [skirtModel, skin],
            [new ModId("OtherSkirt")] = [skirtModel],                                            // same skirt model: conflict
            [new ModId("Top")] = ["chara/equipment/e0005/model/c0201e0005_top.mdl"],             // different item: stays on
            [new ModId("SkinSharer")] = ["chara/equipment/e0006/model/c0201e0006_top.mdl", skin], // only a shared body file: stays on
            [new ModId("Hair")] = [skirtModel],                                                  // outside the outfit's scope: never switched off
            // NewMod: not analysed yet
        };
        var outfit = new Outfit(0, "o", [new OutfitMod(new ModId("Skirt"), "Skirt", new Dictionary<string, IReadOnlyList<string>>())],
            OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now);

        var plan = OutfitPlanner.Plan(outfit, new CollectionInfo(new CollectionId(Guid.NewGuid()), "c"), rows, new Dictionary<ModId, ModSettings>(),
            m => categories[m.Directory], active);

        var off = Assert.Single(plan.Changes, c => c.Kind == ChangeKind.Disable);
        Assert.Equal("OtherSkirt", off.Name);
        Assert.Contains("1 of the same file", off.Detail);
        Assert.Contains(plan.Warnings!, w => w.Contains("NewMod"));
    }

    [Fact]
    public async Task Apply_then_undo_restores_mods_options_and_the_exact_glamourer_look()
    {
        using var rig = await Create();
        var design = Guid.NewGuid();
        var plan = await rig.Service.PlanAsync(Outfit(design), Ct);

        var applied = await rig.Service.ApplyAsync(plan, new HashSet<ModId>(), Ct);
        Assert.Empty(applied.Problems);
        Assert.True(rig.On("Skirt") && rig.On("Boots") && !rig.On("OldTop") && rig.On("Hair") && rig.On("Dance"));
        Assert.Equal(["Long"], rig.Engine.SettingsStore[(rig.Coll, new ModId("Skirt"))].SelectedOptions["Length"]);
        Assert.Equal("LOOK-DESIGN", rig.Glamourer.State);
        // Switch-offs happen before switch-ons.
        Assert.Equal(new ModId("OldTop"), rig.Engine.SetEnabledCalls.First().Item2);

        var undone = await rig.Service.UndoAsync(Ct);
        Assert.Empty(undone.Problems);
        Assert.True(!rig.On("Skirt") && !rig.On("Boots") && rig.On("OldTop") && rig.On("Hair"));
        Assert.Equal(["Short"], rig.Engine.SettingsStore[(rig.Coll, new ModId("Skirt"))].SelectedOptions["Length"]);
        Assert.Equal("LOOK-BEFORE", rig.Glamourer.State);
        Assert.Null(rig.Service.LastApply);
    }

    [Fact]
    public async Task Undo_never_puts_one_characters_look_on_another()
    {
        using var rig = await Create();
        var who = new FixedCharacter(new Wardrobe.Contracts.Profiles.CurrentCharacter(1, "a", null));
        var service = new OutfitService(rig.Engine, rig.Library, rig.Index, new MemoryOutfits(), rig.Glamourer, character: who);
        await service.ApplyAsync(await service.PlanAsync(Outfit(Guid.NewGuid()), Ct), new HashSet<ModId>(), Ct);
        var record = service.LastApply!;

        foreach (var other in new[] { new Wardrobe.Contracts.Profiles.CurrentCharacter(2, "b", null), null })
        {
            who.Who = other;
            foreach (var r in new[] { await service.UndoAsync(Ct), await service.RestoreAsync(record, Ct) })
                Assert.Contains("another character", Assert.Single(r.Problems));
            Assert.Equal("LOOK-DESIGN", rig.Glamourer.State);
            Assert.True(rig.On("Skirt"));
        }

        who.Who = new(1, "a", null);
        Assert.Empty((await service.UndoAsync(Ct)).Problems);
        Assert.Equal("LOOK-BEFORE", rig.Glamourer.State);
        Assert.Null(service.LastApply);
    }

    [Fact]
    public async Task Planning_follows_the_collection_the_character_uses_now()
    {
        using var rig = await Create();
        var other = new CollectionInfo(new CollectionId(Guid.NewGuid()), "Alt");
        rig.Engine.LocalCollection = other; // changed character; the library was not refreshed yet
        var plan = await rig.Service.PlanAsync(Outfit(), Ct);
        Assert.Equal(other.Id, plan.Collection.Id);

        rig.Engine.LocalCollection = new CollectionInfo(new CollectionId(Guid.NewGuid()), "Third");
        rig.Engine.SetEnabledCalls.Clear();
        Assert.Contains("another Penumbra collection", Assert.Single((await rig.Service.ApplyAsync(plan, new HashSet<ModId>(), Ct)).Problems));
        Assert.Empty(rig.Engine.SetEnabledCalls);
        Assert.Null(rig.Service.LastApply);
    }

    [Fact]
    public async Task Only_one_outfit_is_put_on_at_a_time()
    {
        using var rig = await Create();
        var plan = await rig.Service.PlanAsync(Outfit(), Ct);
        ApplyOutcome? second = null;
        rig.Engine.OnSetOptions = () =>
        {
            rig.Engine.OnSetOptions = null;
            second = rig.Service.ApplyAsync(plan, new HashSet<ModId>(), Ct).GetAwaiter().GetResult();
            return EngineResult.Ok();
        };
        Assert.False((await rig.Service.ApplyAsync(plan, new HashSet<ModId>(), Ct)).Busy);
        Assert.True(second!.Busy);
        Assert.False((await rig.Service.ApplyAsync(plan, new HashSet<ModId>(), Ct)).Busy); // free again
    }

    [Fact]
    public async Task Undo_makes_a_mod_follow_its_parent_collection_again()
    {
        using var rig = await Create();
        rig.Engine.Caps = new EngineCapabilitySetBuilder()
            .Supported(EngineCapability.EnumerateMods).Supported(EngineCapability.ReadModSettings)
            .Supported(EngineCapability.SetModEnabled).Supported(EngineCapability.SetModOptions).Supported(EngineCapability.SetModInheritance)
            .Supported(EngineCapability.ReadCollectionAssignments).Build();
        var skirt = new ModId("Skirt");
        rig.Engine.ParentSettings[skirt] = new ModSettings(false, 3, new Dictionary<string, IReadOnlyList<string>> { ["Length"] = ["Short"] }, true, false);
        rig.Engine.SettingsStore[(rig.Coll, skirt)] = rig.Engine.ParentSettings[skirt];
        await rig.Service.ApplyAsync(await rig.Service.PlanAsync(Outfit(), Ct), new HashSet<ModId>(), Ct);
        Assert.False(rig.Engine.SettingsStore[(rig.Coll, skirt)].Inherited);

        Assert.Empty((await rig.Service.UndoAsync(Ct)).Problems);
        var back = rig.Engine.SettingsStore[(rig.Coll, skirt)];
        Assert.Equal((true, false, 3, "Short"), (back.Inherited, back.Enabled, back.Priority, back.SelectedOptions["Length"].Single()));
        Assert.False(rig.On("Boots"));
    }

    [Fact]
    public async Task A_look_that_could_not_be_put_back_can_be_undone_again()
    {
        using var rig = await Create();
        await rig.Service.ApplyAsync(await rig.Service.PlanAsync(Outfit(Guid.NewGuid()), Ct), new HashSet<ModId>(), Ct);
        rig.Glamourer.FailState = true;
        Assert.True((await rig.Service.UndoAsync(Ct)).LookFailed);
        Assert.False(rig.On("Skirt"));
        Assert.NotNull(rig.Service.LastApply);

        await rig.Engine.SetEnabledAsync(rig.Coll, new ModId("Skirt"), true, Ct); // the user's own later choice
        rig.Glamourer.FailState = false;
        Assert.Empty((await rig.Service.UndoAsync(Ct)).Problems);
        Assert.Equal("LOOK-BEFORE", rig.Glamourer.State);
        Assert.True(rig.On("Skirt"));
        Assert.Null(rig.Service.LastApply);
    }

    [Theory]
    [InlineData(null, null, true)] // a new outfit, or one that never had a look
    [InlineData(null, "old", false)]
    [InlineData("new", "old", true)]
    public void A_look_that_could_not_be_read_never_replaces_a_saved_one(string? read, string? saved, bool replaces)
        => Assert.Equal(replaces, new LookCapture(CaptureMode.CompleteOutfit, read, null, [], false).CanReplace(saved));

    [Fact]
    public async Task Wearing_or_undoing_an_outfit_forgets_items_worn_from_a_mod()
    {
        using var rig = await Create();
        var wear = new WearService(rig.Glamourer, null, rig.Service);
        var mod = new ModId("Skirt");
        rig.Glamourer.StateJson = """{"Equipment":{"Body":{"ItemId":5,"Stain":1,"Stain2":0}}}""";
        async Task Wear()
        {
            Assert.True((await wear.WearAsync(mod, [new WearItem(GearSlot.Body, 5, "Coat")], Ct)).Ok);
            Assert.Single(wear.ItemsOn(mod));
        }

        await Wear();
        await rig.Service.ApplyAsync(await rig.Service.PlanAsync(Outfit(Guid.NewGuid()), Ct), new HashSet<ModId>(), Ct);
        Assert.Empty(wear.ItemsOn(mod));
        Assert.Null(wear.UndoLabel);

        await Wear();
        await rig.Service.UndoAsync(Ct);
        Assert.Empty(wear.ItemsOn(mod));
    }

    [Fact]
    public async Task Unticked_switch_offs_are_kept_on()
    {
        using var rig = await Create();
        var plan = await rig.Service.PlanAsync(Outfit(), Ct);

        await rig.Service.ApplyAsync(plan, new HashSet<ModId> { new("OldTop") }, Ct);

        Assert.True(rig.On("OldTop"));
        Assert.True(rig.On("Skirt"));
        Assert.Empty(rig.Glamourer.Calls); // no design in this outfit: Glamourer untouched
    }

    [Fact]
    public async Task Saving_the_current_look_captures_enabled_clothing_with_options()
    {
        using var rig = await Create();
        await rig.Engine.SetEnabledAsync(rig.Coll, new ModId("Skirt"), true, Ct);
        await rig.Library.RefreshAsync(Ct);

        var current = rig.Service.CurrentOutfitMods().Select(r => r.Name).Order().ToList();
        Assert.Equal(["OldTop", "Skirt"], current); // hair and animations are not outfit material

        var id = await rig.Service.SaveAsync(0, "Casual", rig.Service.CurrentOutfitMods().Select(r => r.Id).ToList(), null, null, Ct);
        var saved = rig.Service.Outfits.Single(o => o.Id == id);
        Assert.Equal(["Short"], saved.Mods.Single(m => m.Name == "Skirt").Options["Length"]);
        Assert.Equal(OutfitPlanner.DefaultScope, saved.Scope);
    }

    [Fact]
    public async Task Saved_look_keeps_state_options_and_priorities_and_wearing_it_puts_them_back_with_undo()
    {
        using var rig = await Create();
        await rig.Engine.SetPriorityAsync(rig.Coll, new ModId("OldTop"), 7, Ct);
        await rig.Engine.SetOptionsAsync(rig.Coll, new ModId("OldTop"), "Fit", ["Loose"], Ct);

        var capture = await rig.Service.CaptureAsync(CaptureMode.CompleteOutfit, Ct);
        Assert.Equal(rig.Glamourer.StateJson, capture.GlamourerState);
        Assert.Equal(["OldTop"], capture.Mods.Select(m => m.Name));
        Assert.Empty((await rig.Service.CaptureAsync(CaptureMode.AppearanceOnly, Ct)).Mods);
        Assert.Equal(["OldTop", "Hair", "Dance"], (await rig.Service.CaptureAsync(CaptureMode.FullCollection, Ct)).Mods.Select(m => m.Name));

        var id = await rig.Service.SaveLookAsync(new SaveLookRequest(0, " Cozy ", "Casual", ["winter", "Winter", " "], CaptureMode.CompleteOutfit,
            LookParts.Equipment | LookParts.EnabledMods | LookParts.ModOptions | LookParts.ModPriorities, [new ModId("OldTop")], capture.GlamourerState,
            "  ", "pic.png", null), Ct);
        var saved = Assert.Single(rig.Service.Outfits, o => o.Id == id);
        Assert.Equal(("Cozy", "Casual", "pic.png", (string?)null), (saved.Name, saved.Category, saved.ImageFile, saved.Note));
        Assert.Equal(["winter"], saved.Tags);
        var mod = Assert.Single(saved.Mods);
        Assert.Equal((7, "Loose"), (mod.Priority, mod.Options["Fit"][0]));

        // Change things, then wear it.
        await rig.Engine.SetPriorityAsync(rig.Coll, new ModId("OldTop"), 1, Ct);
        await rig.Engine.SetOptionsAsync(rig.Coll, new ModId("OldTop"), "Fit", ["Tight"], Ct);
        rig.Engine.SetPriorityCalls.Clear();
        var plan = await rig.Service.PlanAsync(saved, Ct);
        var outcome = await rig.Service.ApplyAsync(plan, new HashSet<ModId>(), Ct);
        Assert.Empty(outcome.Problems);
        Assert.Equal(7, rig.Engine.SettingsStore[(rig.Coll, new ModId("OldTop"))].Priority);
        Assert.Equal(["Loose"], rig.Engine.SettingsStore[(rig.Coll, new ModId("OldTop"))].SelectedOptions["Fit"]);
        var applied = Assert.Single(rig.Glamourer.Calls, c => c.StartsWith("json ", StringComparison.Ordinal));
        Assert.Contains("\"Apply\":true", applied);        // equipment ticked
        Assert.Contains("\"ApplyStain\":false", applied);  // dyes not ticked
        Assert.DoesNotContain(rig.Glamourer.Calls, c => c.StartsWith("design ", StringComparison.Ordinal));

        await rig.Service.UndoAsync(Ct);
        Assert.Equal(1, rig.Engine.SettingsStore[(rig.Coll, new ModId("OldTop"))].Priority);
        Assert.Equal(["Tight"], rig.Engine.SettingsStore[(rig.Coll, new ModId("OldTop"))].SelectedOptions["Fit"]);
        Assert.Equal("state LOOK-BEFORE", rig.Glamourer.Calls[^1]);
    }

    [Fact]
    public async Task Cropping_the_picture_changes_only_the_picture()
    {
        using var rig = await Create();
        var id = await rig.Service.SaveLookAsync(new SaveLookRequest(0, "Cozy", "Casual", ["warm"], CaptureMode.CompleteOutfit, LookParts.All,
            [new ModId("OldTop")], rig.Glamourer.StateJson, null, "shot.png", null), Ct);
        var before = Assert.Single(rig.Service.Outfits);
        var edit = new PictureEdit("shot.png", 0.25f, 0, 0.5f, 1, PictureAspect.WardrobeCard, false, 1, false, true, 1);

        await rig.Service.SetImageAsync(id, "crop1.jpg", edit, Ct);
        var after = Assert.Single(rig.Service.Outfits);
        Assert.Equal(("crop1.jpg", edit, "shot.png"), (after.ImageFile, after.PictureEdit, after.OriginalImage));
        Assert.Equal((before.Name, before.Category, before.Snapshot, before.Favourite, before.ProfileId), (after.Name, after.Category, after.Snapshot, after.Favourite, after.ProfileId));
        Assert.Equal(before.Mods, after.Mods);
        Assert.True(rig.Service.PictureInUse("shot.png"));   // the original is kept for re-cropping
        Assert.True(rig.Service.PictureInUse("crop1.jpg"));
        Assert.False(rig.Service.PictureInUse("other.png"));

        // Editing the outfit in the save dialog keeps the crop; removing the picture drops it.
        await rig.Service.SaveLookAsync(new SaveLookRequest(id, "Cozy 2", "Casual", [], CaptureMode.CompleteOutfit, LookParts.All,
            [new ModId("OldTop")], rig.Glamourer.StateJson, null, "crop1.jpg", null, RefreshModSettings: false, PictureEdit: edit), Ct);
        Assert.Equal(edit, Assert.Single(rig.Service.Outfits).PictureEdit);
        await rig.Service.SetImageAsync(id, null, edit, Ct);
        var none = Assert.Single(rig.Service.Outfits);
        Assert.Equal((null, null), (none.ImageFile, none.PictureEdit));
        Assert.False(rig.Service.PictureInUse("shot.png"));
    }

    [Fact]
    public async Task A_family_star_goes_off_with_its_variants_stars_and_survives_ungrouping()
    {
        using var rig = await Create();
        var ids = new List<long>();
        foreach (var name in new[] { "Day", "Night" })
            ids.Add(await rig.Service.SaveOutfitAsync(new Outfit(0, name, [], OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now), Ct));
        List<string> Starred() => rig.Service.Outfits.Where(o => o.Favourite).Select(o => o.Name).Order().ToList();
        var families = new OutfitFamilies(new OutfitFamilyTests.MemorySettings());

        // Starred before it joined: off clears both stars, so the card is not starred any more.
        await rig.Service.SetFavouriteAsync(ids[0], true, Ct);
        await families.AddAsync(rig.Service.Outfits.Single(o => o.Id == ids[0]), [ids[1]]);
        await FamilyStars.SetAsync(families, rig.Service, families.All[0], rig.Service.Outfits, on: false);
        Assert.False(Assert.Single(OutfitFamilies.Group(rig.Service.Outfits, families.All, new GalleryQuery(), grouped: true)).Favourite);

        // Only the family is starred: ungrouping hands the star to its variants.
        await FamilyStars.SetAsync(families, rig.Service, families.All[0], rig.Service.Outfits, on: true);
        Assert.Empty(Starred());
        await FamilyStars.UngroupAsync(families, rig.Service, families.All[0]);
        Assert.Empty(families.All);
        Assert.Equal(["Day", "Night"], Starred());

        // A variant's own star says which one is the favourite.
        await rig.Service.SetFavouriteAsync(ids[1], false, Ct);
        await families.AddAsync(rig.Service.Outfits.Single(o => o.Id == ids[0]), [ids[1]]);
        await FamilyStars.UngroupAsync(families, rig.Service, families.All[0]);
        Assert.Equal(["Day"], Starred());

        // Grouped around a starred outfit, which is then un-starred on its own card (not grouped): nothing brings the star back.
        await families.AddAsync(rig.Service.Outfits.Single(o => o.Id == ids[0]), [ids[1]]);
        await rig.Service.SetFavouriteAsync(ids[0], false, Ct);
        Assert.False(Assert.Single(OutfitFamilies.Group(rig.Service.Outfits, families.All, new GalleryQuery(), grouped: true)).Favourite);

        // Taken out one by one, the last one keeps the star only the family had.
        await FamilyStars.SetAsync(families, rig.Service, families.All[0], rig.Service.Outfits, on: true);
        await FamilyStars.MakeStandaloneAsync(families, rig.Service, ids[1]);
        Assert.Empty(Starred());
        await FamilyStars.MakeStandaloneAsync(families, rig.Service, ids[0]);
        Assert.Empty(families.All);
        Assert.Equal(["Day"], Starred());
    }

    [Fact]
    public async Task Editing_keeps_saved_mod_settings_favourite_and_look_unless_recaptured()
    {
        using var rig = await Create();
        await rig.Engine.SetPriorityAsync(rig.Coll, new ModId("OldTop"), 7, Ct);
        await rig.Engine.SetOptionsAsync(rig.Coll, new ModId("OldTop"), "Fit", ["Loose"], Ct);
        var id = await rig.Service.SaveLookAsync(new SaveLookRequest(0, "Cozy", null, [], CaptureMode.CompleteOutfit, LookParts.All,
            [new ModId("OldTop")], rig.Glamourer.StateJson, null, null, null), Ct);
        await rig.Service.SetFavouriteAsync(id, true, Ct);
        await rig.Service.SetImageAsync(id, "new.png", ct: Ct);
        var saved = Assert.Single(rig.Service.Outfits);
        Assert.Equal((true, "new.png"), (saved.Favourite, saved.ImageFile));
        Assert.Equal(saved.Snapshot, Assert.Single(rig.Service.Outfits).Snapshot);

        // Settings change in game; renaming the outfit must not take them over.
        await rig.Engine.SetPriorityAsync(rig.Coll, new ModId("OldTop"), 1, Ct);
        await rig.Engine.SetOptionsAsync(rig.Coll, new ModId("OldTop"), "Fit", ["Tight"], Ct);
        await rig.Service.SaveLookAsync(new SaveLookRequest(id, "Cozy renamed", null, [], CaptureMode.CompleteOutfit, LookParts.All,
            [new ModId("OldTop")], saved.Snapshot!.GlamourerState, null, "new.png", null, RefreshModSettings: false), Ct);
        var renamed = Assert.Single(rig.Service.Outfits);
        Assert.Equal(("Cozy renamed", true, 7, "Loose"), (renamed.Name, renamed.Favourite, renamed.Mods[0].Priority, renamed.Mods[0].Options["Fit"][0]));

        // "Capture my current look" takes the current ones.
        await rig.Service.SaveLookAsync(new SaveLookRequest(id, "Cozy renamed", null, [], CaptureMode.CompleteOutfit, LookParts.All,
            [new ModId("OldTop")], saved.Snapshot!.GlamourerState, null, "new.png", null, RefreshModSettings: true), Ct);
        Assert.Equal((1, "Tight"), (rig.Service.Outfits[0].Mods[0].Priority, rig.Service.Outfits[0].Mods[0].Options["Fit"][0]));
    }

    [Fact]
    public async Task One_click_wear_only_stops_for_things_that_need_attention()
    {
        using var rig = await Create();
        var normal = await rig.Service.PlanAsync(Outfit() with { Mods = Outfit().Mods.Take(2).ToList() }, Ct);
        Assert.Empty(rig.Service.AttentionFor(normal)); // conflicting clothing is switched off by default, no question needed

        var missing = await rig.Service.PlanAsync(Outfit(), Ct);
        Assert.Contains(rig.Service.AttentionFor(missing), a => a.Contains("not installed"));

        var full = Outfit() with
        {
            Mods = Outfit().Mods.Take(1).ToList(),
            Snapshot = new OutfitSnapshot(CaptureMode.FullCollection, LookParts.All, rig.Glamourer.StateJson, [], "c"),
        };
        Assert.Contains(rig.Service.AttentionFor(await rig.Service.PlanAsync(full, Ct)), a => a.Contains("switch off"));

        rig.Glamourer.NeedsRefresh = true; // Glamourer not available
        Assert.Contains(rig.Service.AttentionFor(await rig.Service.PlanAsync(full with { Snapshot = full.Snapshot! with { Mode = CaptureMode.CompleteOutfit } }, Ct)),
            a => a.Contains("Glamourer"));
    }

    [Fact]
    public async Task Applied_check_reads_settings_and_glamourer_once()
    {
        using var rig = await Create();
        var id = await rig.Service.SaveLookAsync(new SaveLookRequest(0, "Now", null, [], CaptureMode.CompleteOutfit, LookParts.All,
            [new ModId("OldTop")], rig.Glamourer.StateJson, null, null, null), Ct);
        var other = await rig.Service.SaveLookAsync(new SaveLookRequest(0, "Other", null, [], CaptureMode.CompleteOutfit, LookParts.EnabledMods,
            [new ModId("Skirt")], null, null, null, null), Ct);
        var applied = await rig.Service.AppliedAsync(rig.Service.Outfits, Ct);
        Assert.Contains(id, applied);
        Assert.DoesNotContain(other, applied); // Skirt is off
    }
}
