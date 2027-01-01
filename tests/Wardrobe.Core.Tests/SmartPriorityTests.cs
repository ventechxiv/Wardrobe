using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Imports;
using Wardrobe.Contracts.Priority;
using Wardrobe.Core.Library;
using Wardrobe.Core.Priority;

namespace Wardrobe.Core.Tests;

internal static class Fixtures
{
    public const string Top = "chara/equipment/e0100/model/c0201e0100_top.mdl";
    public const string TopTex = "chara/equipment/e0100/texture/v01_c0201e0100_top_d.tex";
    public const string Dwn = "chara/equipment/e0100/model/c0201e0100_dwn.mdl";
    public const string GlvTex = "chara/equipment/e0100/texture/v01_c0201e0100_glv_d.tex";
    public const string Glv = "chara/equipment/e0100/model/c0201e0100_glv.mdl";
    public const string Skin = "chara/human/c0201/obj/body/b0001/texture/c0201b0001_d.tex";
    public const string Unrelated = "chara/equipment/e0500/model/c0201e0500_sho.mdl";

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoOptions = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>Default data with the given paths, plus optional "Group/Option" → paths.</summary>
    public static ModContents Contents(string id, string[] defaults, params (string Group, string Option, string[] Paths)[] options)
    {
        var list = new List<ModOptionContents> { Opt(null, null, id, defaults) };
        list.AddRange(options.Select(o => Opt(o.Group, o.Option, id, o.Paths)));
        var defaultsSel = options.GroupBy(o => o.Group).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[g.First().Option]);
        return new ModContents(new ModId(id), "fp-" + id, 4, list, DefaultSelections: defaultsSel);
    }

    private static ModOptionContents Opt(string? group, string? option, string id, string[] paths)
        => new(group, option, paths.Select(p => new ResourceRedirect(p, $"files/{id}/{Path.GetFileName(p)}", RedirectKind.File)).ToList(), new Dictionary<string, int>());

    public static ModSettings On(int priority, IReadOnlyDictionary<string, IReadOnlyList<string>>? options = null, bool inherited = false)
        => new(true, priority, options ?? NoOptions, inherited, false);

    public static ModSettings Off(int priority) => new(false, priority, NoOptions, false, false);
}

public sealed class SmartPriorityPlannerTests
{
    private static readonly CollectionInfo Coll = new(new CollectionId(Guid.NewGuid()), "Self");
    private static readonly Dictionary<ModId, IReadOnlyList<ProtectionKind>> NoProtection = new();

    private static EnabledMod M(string id, ModSettings s, params string[] paths)
        => new(new ModId(id), id, s, Fixtures.Contents(id, paths));

    private static PriorityPlan Plan(ModSettings? c, ModContents contents, IReadOnlyList<EnabledMod> others,
        Dictionary<ModId, IReadOnlyList<ProtectionKind>>? protections = null, bool allowOverride = false)
        => SmartPriorityPlanner.Plan(new PlanRequest(new ModId("C"), "C", Coll, c, contents, others, protections ?? NoProtection, allowOverride));

    private static ModContents CTop => Fixtures.Contents("C", [Fixtures.Top, Fixtures.TopTex]);

    [Fact]
    public void Raises_to_one_above_the_highest_conflicting_priority()
    {
        var plan = Plan(Fixtures.Off(0), CTop, [M("A", Fixtures.On(10), Fixtures.Top), M("B", Fixtures.On(15), Fixtures.Top, Fixtures.TopTex)]);

        Assert.Equal(PlanOutcome.RaisePriority, plan.Outcome);
        Assert.Equal(16, plan.NewPriority);
        Assert.Equal(["B", "A"], plan.Conflicts.Select(c => c.Name));
        Assert.False(plan.RequiresConfirmation);
    }

    [Fact]
    public void Unrelated_and_disabled_high_priority_mods_do_not_inflate_the_result()
    {
        var plan = Plan(Fixtures.Off(0), CTop,
        [
            M("A", Fixtures.On(10), Fixtures.Top),
            M("Big", Fixtures.On(900), Fixtures.Unrelated),
            M("Off", Fixtures.Off(500), Fixtures.Top),
        ]);

        Assert.Equal(11, plan.NewPriority);
        Assert.Equal(["A"], plan.Conflicts.Select(c => c.Name));
    }

    [Fact]
    public void Already_winning_mod_keeps_its_priority()
    {
        var on = Plan(Fixtures.On(20), CTop, [M("A", Fixtures.On(10), Fixtures.Top)]);
        Assert.Equal((PlanOutcome.AlreadyWins, 20, false), (on.Outcome, on.NewPriority, on.ChangesPriority));
        Assert.Empty(on.Losers); // enabled and higher: nobody loses anything new

        var off = Plan(Fixtures.Off(20), CTop, [M("A", Fixtures.On(10), Fixtures.Top)]);
        Assert.Equal(PlanOutcome.AlreadyWins, off.Outcome);
        Assert.Single(off.Losers); // enabling it takes the top from A
    }

    [Fact]
    public void Equal_priority_is_not_treated_as_winning()
    {
        var plan = Plan(Fixtures.On(15), CTop, [M("B", Fixtures.On(15), Fixtures.Top)]);
        Assert.Null(plan.Conflicts[0].OtherWinsNow);
        Assert.Equal((PlanOutcome.RaisePriority, 16), (plan.Outcome, plan.NewPriority));
    }

    [Fact]
    public void Cannot_beat_the_maximum_priority()
    {
        var plan = Plan(Fixtures.Off(0), CTop, [M("B", Fixtures.On(int.MaxValue), Fixtures.Top)]);
        Assert.Equal(PlanOutcome.CannotWin, plan.Outcome);
        Assert.NotNull(plan.BlockReason);
    }

    [Fact]
    public void Negative_priorities_are_handled()
    {
        var plan = Plan(Fixtures.Off(-20), CTop, [M("B", Fixtures.On(-5), Fixtures.Top)]);
        Assert.Equal(-4, plan.NewPriority);
    }

    [Fact]
    public void Protected_mods_block_until_explicitly_overridden()
    {
        var protections = new Dictionary<ModId, IReadOnlyList<ProtectionKind>> { [new ModId("B")] = [ProtectionKind.BodyFramework] };
        var others = new[] { M("B", Fixtures.On(15), Fixtures.Top) };

        var blocked = Plan(Fixtures.Off(0), CTop, others, protections);
        Assert.Equal(PlanOutcome.Blocked, blocked.Outcome);
        Assert.Contains("BodyFramework", blocked.BlockReason);

        var forced = Plan(Fixtures.Off(0), CTop, others, protections, allowOverride: true);
        Assert.Equal((PlanOutcome.RaisePriority, 16), (forced.Outcome, forced.NewPriority));
        Assert.Contains(forced.SideEffects, s => s.StartsWith("Protection overridden", StringComparison.Ordinal));
    }

    [Fact]
    public void A_protected_mod_that_already_loses_does_not_block()
    {
        var protections = new Dictionary<ModId, IReadOnlyList<ProtectionKind>> { [new ModId("B")] = [ProtectionKind.Protected] };
        var plan = Plan(Fixtures.On(5), CTop, [M("A", Fixtures.On(10), Fixtures.Top), M("B", Fixtures.On(1), Fixtures.Top)], protections);
        Assert.Equal((PlanOutcome.RaisePriority, 11), (plan.Outcome, plan.NewPriority));
    }

    [Fact]
    public void Priority_locked_mod_is_never_raised()
    {
        var protections = new Dictionary<ModId, IReadOnlyList<ProtectionKind>> { [new ModId("C")] = [ProtectionKind.PriorityLocked] };
        Assert.Equal(PlanOutcome.Blocked, Plan(Fixtures.Off(0), CTop, [M("A", Fixtures.On(10), Fixtures.Top)], protections).Outcome);
        Assert.Equal(PlanOutcome.AlreadyWins, Plan(Fixtures.Off(50), CTop, [M("A", Fixtures.On(10), Fixtures.Top)], protections).Outcome);
    }

    [Fact]
    public void Shared_body_resources_and_other_slots_need_confirmation()
    {
        var c = Fixtures.Contents("C", [Fixtures.Top, Fixtures.Skin, Fixtures.GlvTex]);
        var plan = Plan(Fixtures.Off(0), c, [M("Body", Fixtures.On(50), Fixtures.Skin), M("Gloves", Fixtures.On(3), Fixtures.Glv, Fixtures.GlvTex)]);

        Assert.Equal(51, plan.NewPriority);
        Assert.True(plan.RequiresConfirmation);
        Assert.Contains(plan.SideEffects, s => s.Contains("'Body'") && s.Contains("body, skin"));
        Assert.Contains(plan.SideEffects, s => s.Contains("'Gloves'") && s.Contains("another equipment slot"));
        var gloves = plan.Conflicts.Single(x => x.Name == "Gloves");
        Assert.Equal(ConflictKind.Partial, gloves.Kind);
        Assert.Equal([Fixtures.GlvTex], gloves.CrossSlotPaths);
    }

    [Fact]
    public void Conflict_kinds_are_distinguished()
    {
        var plan = Plan(Fixtures.Off(0), CTop,
        [
            M("Same", Fixtures.On(1), Fixtures.Top, Fixtures.TopTex),
            M("Inside", Fixtures.On(1), Fixtures.Top),
            M("Bigger", Fixtures.On(1), Fixtures.Top, Fixtures.Dwn),
        ]);

        var kinds = plan.Conflicts.ToDictionary(c => c.Name, c => c.Kind);
        Assert.Equal(ConflictKind.MutuallyExclusive, kinds["Same"]);
        Assert.Equal(ConflictKind.Direct, kinds["Inside"]);
        Assert.Equal(ConflictKind.Partial, kinds["Bigger"]);
        Assert.Equal(1, plan.Conflicts.Single(c => c.Name == "Bigger").SharedKinds[ResourceKind.Model]);
    }

    [Fact]
    public void Unselected_options_only_give_potential_conflicts()
    {
        var c = Fixtures.Contents("C", [Fixtures.Top], ("Pants", "Short", []), ("Pants", "Long", [Fixtures.Dwn]));
        var legs = M("Legs", Fixtures.On(30), Fixtures.Dwn);

        var shortPlan = Plan(Fixtures.On(0, new Dictionary<string, IReadOnlyList<string>> { ["Pants"] = ["Short"] }), c, [legs]);
        Assert.Equal(PlanOutcome.NoConflicts, shortPlan.Outcome);
        var potential = Assert.Single(shortPlan.PotentialConflicts);
        Assert.Equal(["Pants/Long"], potential.Options);

        var longPlan = Plan(Fixtures.On(0, new Dictionary<string, IReadOnlyList<string>> { ["Pants"] = ["Long"] }), c, [legs]);
        Assert.Equal((PlanOutcome.RaisePriority, 31), (longPlan.Outcome, longPlan.NewPriority));
    }

    [Fact]
    public void A_mod_without_settings_is_planned_with_its_default_options()
    {
        var c = Fixtures.Contents("C", [], ("Pants", "Long", [Fixtures.Dwn]), ("Pants", "Short", []));
        var plan = Plan(null, c, [M("Legs", Fixtures.On(2), Fixtures.Dwn)]);
        Assert.Equal(["Long"], plan.Options["Pants"]);
        Assert.Equal(3, plan.NewPriority);
        Assert.False(plan.HasSettings);
    }

    [Fact]
    public void Other_mods_use_their_own_selected_options()
    {
        var other = new EnabledMod(new ModId("Legs"), "Legs",
            Fixtures.On(9, new Dictionary<string, IReadOnlyList<string>> { ["Len"] = ["Mini"] }),
            Fixtures.Contents("Legs", [], ("Len", "Mini", [Fixtures.Unrelated]), ("Len", "Maxi", [Fixtures.Top])));
        Assert.Equal(PlanOutcome.NoConflicts, Plan(Fixtures.Off(0), CTop, [other]).Outcome);
    }

    [Fact]
    public void Unanalysed_mods_and_inherited_settings_are_explained()
    {
        var plan = Plan(Fixtures.On(0, inherited: true), CTop, [new EnabledMod(new ModId("New"), "New", Fixtures.On(1), null)]);
        Assert.Contains(plan.Notes, n => n.Contains("not analysed") && n.Contains("New"));
        Assert.Contains(plan.Notes, n => n.Contains("parent collection"));
    }
}

public sealed class PriorityNormalizerTests
{
    private static (ModId, string, ModSettings) S(string id, int p, bool inherited = false) => (new ModId(id), id, Fixtures.On(p, inherited: inherited));

    [Fact]
    public void Keeps_every_order_and_tie_while_compacting()
    {
        var mods = new[] { S("a", -50), S("b", -3), S("c", 0), S("d", 7), S("e", 7), S("f", 1000), S("g", 5, inherited: true) };
        var (steps, block) = PriorityNormalizer.Plan(mods, new Dictionary<ModId, IReadOnlyList<ProtectionKind>>());

        Assert.Null(block);
        var after = mods.Where(m => !m.Item3.Inherited)
            .ToDictionary(m => m.Item2, m => steps.FirstOrDefault(s => s.Mod == m.Item1)?.To ?? m.Item3.Priority);
        Assert.Equal(new Dictionary<string, int> { ["a"] = -2, ["b"] = -1, ["c"] = 0, ["d"] = 1, ["e"] = 1, ["f"] = 2 }, after);
        Assert.DoesNotContain(steps, s => s.Name == "g");

        var (again, _) = PriorityNormalizer.Plan(after.Select(kv => S(kv.Key, kv.Value)).ToList(), new Dictionary<ModId, IReadOnlyList<ProtectionKind>>());
        Assert.Empty(again);
    }

    [Fact]
    public void Refuses_to_move_locked_mods()
    {
        var (_, block) = PriorityNormalizer.Plan([S("a", 40)],
            new Dictionary<ModId, IReadOnlyList<ProtectionKind>> { [new ModId("a")] = [ProtectionKind.PriorityLocked] });
        Assert.NotNull(block);
    }
}

internal sealed class MemoryPriorityStore : IPriorityStore, ISettingsStore
{
    public readonly List<ModProtection> Protections = [];
    public readonly List<ModTransaction> Transactions = [];
    public readonly Dictionary<ModId, ModContents> Stored = [];
    private readonly Dictionary<string, string> settings = [];

    public Task<IReadOnlyList<ModProtection>> GetProtectionsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ModProtection>>(Protections.ToList());

    public Task SetProtectionAsync(ModId mod, ProtectionKind kind, bool on, CancellationToken ct = default)
    {
        Protections.RemoveAll(p => p.Mod == mod && p.Kind == kind);
        if (on)
            Protections.Add(new ModProtection(mod, kind, DateTimeOffset.Now));
        return Task.CompletedTask;
    }

    public Task<long> AddTransactionAsync(ModTransaction t, CancellationToken ct = default)
    {
        var id = Transactions.Count + 1L;
        Transactions.Add(t with { Id = id });
        return Task.FromResult(id);
    }

    public Task<IReadOnlyList<ModTransaction>> GetTransactionsAsync(int limit = 200, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<ModTransaction>>(Transactions.OrderByDescending(t => t.Id).Take(limit).ToList());

    public Task MarkUndoneAsync(long id, DateTimeOffset at, CancellationToken ct = default)
    {
        var i = Transactions.FindIndex(t => t.Id == id);
        Transactions[i] = Transactions[i] with { UndoneAt = at };
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<ModId, ModContents>> GetStoredContentsAsync(IReadOnlyCollection<ModId> mods, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<ModId, ModContents>>(Stored.Where(kv => mods.Contains(kv.Key)).ToDictionary());

    public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult(settings.GetValueOrDefault(key));

    public Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        settings[key] = value;
        return Task.CompletedTask;
    }
}

public sealed class SmartPriorityServiceTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly FakeEngine engine = new();
    private readonly MemoryPriorityStore store = new();
    private readonly ModLibraryService library;
    private readonly SmartPriorityService service;
    private readonly CollectionId self;
    private static readonly ModId C = new("C"), A = new("A"), B = new("B");

    public SmartPriorityServiceTests()
    {
        engine.Caps = new EngineCapabilitySetBuilder()
            .Supported(EngineCapability.EnumerateMods).Supported(EngineCapability.ReadModSettings)
            .Supported(EngineCapability.SetModEnabled).Supported(EngineCapability.SetModPriority)
            .Supported(EngineCapability.SetModInheritance).Supported(EngineCapability.ReadCollectionAssignments)
            .Supported(EngineCapability.ResolvePath).Build();
        self = engine.LocalCollection!.Id;
        foreach (var (id, paths) in new[] { (C, new[] { Fixtures.Top, Fixtures.TopTex }), (A, new[] { Fixtures.Top }), (B, new[] { Fixtures.Top, Fixtures.Dwn }) })
        {
            engine.InstalledMods[id] = id.Directory;
            engine.Contents[id] = store.Stored[id] = Fixtures.Contents(id.Directory, paths);
        }

        engine.SettingsStore[(self, A)] = Fixtures.On(10);
        engine.SettingsStore[(self, B)] = Fixtures.On(15);
        // The fake "Penumbra" resolves contested paths to the enabled mod with the strictly highest priority.
        engine.Resolve = path => Winner(path) is { } w ? $"G:/Mods/{w.Directory}/files/x.mdl" : path;
        library = new ModLibraryService(engine);
        service = new SmartPriorityService(engine, library, store, store, TimeSpan.Zero);
    }

    private ModId? Winner(string path)
        => engine.SettingsStore.Where(kv => kv.Key.Item1 == self && kv.Value.Enabled
                && engine.Contents[kv.Key.Item2].Options.Any(o => o.Redirects.Any(r => r.GamePath == path)))
            .OrderByDescending(kv => kv.Value.Priority).Select(kv => (ModId?)kv.Key.Item2).FirstOrDefault();

    private async Task<PriorityPlan> PlanC()
    {
        await library.RefreshAsync(Ct);
        var (plan, error) = await service.PlanAsync(C, ct: Ct);
        Assert.Null(error);
        return plan!;
    }

    [Fact]
    public async Task Activation_raises_minimally_enables_verifies_and_records()
    {
        var plan = await PlanC();
        var result = await service.ActivateAsync(plan, Ct);

        Assert.True(result.Applied, result.Summary);
        Assert.Equal(Fixtures.On(16), engine.SettingsStore[(self, C)] with { SelectedOptions = Fixtures.NoOptions });
        Assert.Equal((true, 1, 1), (result.Verification!.SettingsConfirmed, result.Verification.PathsChecked, result.Verification.PathsWon));
        var tx = Assert.Single(store.Transactions);
        Assert.True(tx.Automatic);
        Assert.Equal(new PriorityChange(C, "C", 0, 16, false, true, false, false), Assert.Single(tx.Changes));
        Assert.Equal(["B", "A"], tx.ConflictingMods);
        // Conflicting mods were neither disabled nor re-prioritised.
        Assert.Equal((Fixtures.On(10), Fixtures.On(15)), (engine.SettingsStore[(self, A)], engine.SettingsStore[(self, B)]));
    }

    [Fact]
    public async Task Other_collections_are_never_touched()
    {
        var other = new CollectionId(Guid.NewGuid());
        engine.SettingsStore[(other, C)] = Fixtures.Off(3);
        engine.SettingsStore[(other, B)] = Fixtures.On(99);

        await service.ActivateAsync(await PlanC(), Ct);

        Assert.Equal((Fixtures.Off(3), Fixtures.On(99)), (engine.SettingsStore[(other, C)], engine.SettingsStore[(other, B)]));
        Assert.All(engine.SetEnabledCalls, c => Assert.Equal(self, c.Item1));
    }

    [Fact]
    public async Task Failed_enable_puts_the_priority_back()
    {
        engine.SettingsStore[(self, C)] = Fixtures.Off(2);
        var plan = await PlanC();
        engine.FailEnable = true;

        var result = await service.ActivateAsync(plan, Ct);

        Assert.False(result.Applied);
        Assert.Contains("put back", result.Summary);
        Assert.Equal([(C, 16), (C, 2)], engine.SetPriorityCalls);
        Assert.Empty(store.Transactions);
    }

    [Fact]
    public async Task Stale_preview_is_not_applied()
    {
        var plan = await PlanC();
        engine.SettingsStore[(self, A)] = Fixtures.On(40); // user changed something in Penumbra meanwhile

        var result = await service.ActivateAsync(plan, Ct);

        Assert.False(result.Applied);
        Assert.Contains("changed since the preview", result.Summary);
        Assert.Empty(engine.SetPriorityCalls);
    }

    [Fact]
    public async Task Undo_restores_and_respects_later_user_changes()
    {
        var first = await service.ActivateAsync(await PlanC(), Ct);
        var undo = await service.UndoAsync(first.TransactionId!.Value, ct: Ct);
        Assert.Equal(1, undo.Restored);
        Assert.Equal(Fixtures.Off(0), engine.SettingsStore[(self, C)] with { SelectedOptions = Fixtures.NoOptions });
        Assert.NotNull(store.Transactions.Single(t => t.Id == first.TransactionId).UndoneAt);
        Assert.Equal(TransactionKind.Undo, store.Transactions[^1].Kind);

        var second = await service.ActivateAsync(await PlanC(), Ct);
        engine.SettingsStore[(self, C)] = Fixtures.On(77); // user's own later decision
        var skipped = await service.UndoAsync(second.TransactionId!.Value, ct: Ct);
        Assert.Equal(0, skipped.Restored);
        Assert.Single(skipped.Skipped);
        Assert.Equal(Fixtures.On(77), engine.SettingsStore[(self, C)]);

        var forced = await service.UndoAsync(second.TransactionId!.Value, force: true, ct: Ct);
        Assert.Equal(1, forced.Restored);
        Assert.Equal(0, engine.SettingsStore[(self, C)].Priority);
    }

    [Fact]
    public async Task Undo_of_an_inherited_setting_restores_inheritance()
    {
        engine.ParentSettings[C] = Fixtures.Off(4);
        engine.SettingsStore[(self, C)] = Fixtures.Off(4) with { Inherited = true };
        var result = await service.ActivateAsync(await PlanC(), Ct);
        Assert.True(result.Applied);

        await service.UndoAsync(result.TransactionId!.Value, ct: Ct);

        Assert.True(engine.SettingsStore[(self, C)].Inherited);
        Assert.Equal(4, engine.SettingsStore[(self, C)].Priority);
    }

    [Fact]
    public async Task Undo_of_an_inherited_setting_keeps_options_chosen_since()
    {
        engine.ParentSettings[C] = new ModSettings(false, 4, new Dictionary<string, IReadOnlyList<string>> { ["Colour"] = ["Red"] }, true, false);
        engine.SettingsStore[(self, C)] = engine.ParentSettings[C];
        var done = await service.ActivateAsync(await PlanC(), Ct);
        await engine.SetOptionsAsync(self, C, "Colour", ["Blue"], Ct);

        Assert.Equal(1, (await service.UndoAsync(done.TransactionId!.Value, ct: Ct)).Restored);
        var s = engine.SettingsStore[(self, C)];
        Assert.Equal(("Blue", 4, false, false), (s.SelectedOptions["Colour"].Single(), s.Priority, s.Enabled, s.Inherited));
    }

    [Theory]
    [InlineData(12, true)]   // between the two own mods: renumbering would change who wins
    [InlineData(-5, false)]  // below everything before and after
    public async Task Normalisation_refuses_to_change_the_order_against_inherited_mods(int inherited, bool refused)
    {
        engine.SettingsStore[(self, C)] = Fixtures.On(inherited) with { Inherited = true };
        engine.HideInherited = true;
        await library.RefreshAsync(Ct);
        var (_, problem) = await service.PlanNormalizationAsync(Ct);
        Assert.Equal(refused, problem?.Contains("inherits from") == true);
    }

    [Fact]
    public async Task Restore_original_and_reset_automatic_changes()
    {
        await service.ActivateAsync(await PlanC(), Ct); // 0 -> 16
        engine.SettingsStore[(self, B)] = Fixtures.On(30);
        await service.ActivateAsync(await PlanC(), Ct); // 16 -> 31
        Assert.Equal(31, engine.SettingsStore[(self, C)].Priority);

        var restored = await service.RestoreOriginalAsync(C, ct: Ct);
        Assert.Equal(1, restored.Restored);
        Assert.Equal(0, engine.SettingsStore[(self, C)].Priority);
        Assert.True(engine.SettingsStore[(self, C)].Enabled); // restore touches priority only

        engine.SettingsStore[(self, C)] = Fixtures.Off(0);
        await service.ActivateAsync(await PlanC(), Ct);
        var reset = await service.ResetAutomaticAsync(ct: Ct);
        Assert.Equal(0, engine.SettingsStore[(self, C)].Priority);
        Assert.NotEmpty(reset.Skipped); // the two older activations no longer match what Wardrobe set
    }

    [Fact]
    public async Task Protection_blocks_activation()
    {
        await store.SetProtectionAsync(B, ProtectionKind.Protected, true, Ct);
        var plan = await PlanC();
        Assert.Equal(PlanOutcome.Blocked, plan.Outcome);

        var result = await service.ActivateAsync(plan, Ct);
        Assert.False(result.Applied);
        Assert.Empty(engine.SetPriorityCalls);
        Assert.Empty(engine.SetEnabledCalls);
    }

    [Fact]
    public async Task Turning_off_last_selected_wins_only_enables()
    {
        await service.SaveSettingsAsync(new SmartPrioritySettings(LastSelectedWins: false), Ct);
        var result = await service.ActivateAsync(await PlanC(), Ct);
        Assert.True(result.Applied);
        Assert.Empty(engine.SetPriorityCalls);
        Assert.False(store.Transactions.Single().Automatic);
        Assert.Equal(0, result.Verification!.PathsWon); // B still wins, and the result says so
    }

    [Fact]
    public async Task Normalisation_is_recorded_and_undoable()
    {
        await library.RefreshAsync(Ct);
        var (steps, problem) = await service.PlanNormalizationAsync(Ct);
        Assert.Null(problem);
        Assert.Equal([("A", 10, 1), ("B", 15, 2)], steps.Select(s => (s.Name, s.From, s.To)));

        var applied = await service.ApplyNormalizationAsync(steps, Ct);
        Assert.Equal(2, applied.Restored);
        Assert.Equal((1, 2), (engine.SettingsStore[(self, A)].Priority, engine.SettingsStore[(self, B)].Priority));

        await service.UndoAsync(store.Transactions.Single().Id, ct: Ct);
        Assert.Equal((10, 15), (engine.SettingsStore[(self, A)].Priority, engine.SettingsStore[(self, B)].Priority));
    }

    public void Dispose() => library.Dispose();
}

public sealed class DefaultSelectionTests
{
    [Fact]
    public void Reads_single_index_and_multi_mask_defaults()
    {
        const string json = """
            { "FileVersion": 4, "Name": "x", "DefaultData": { "Files": {} },
              "Groups": [
                { "Name": "Len", "Type": "Single", "DefaultSettings": 1, "Options": [ { "Name": "Short" }, { "Name": "Long" } ] },
                { "Name": "Extras", "Type": "Multi", "DefaultSettings": 5, "Options": [ { "Name": "A" }, { "Name": "B" }, { "Name": "C" } ] },
                { "Name": "Plain", "Type": "Single", "Options": [ { "Name": "First" }, { "Name": "Second" } ] },
                { "Name": "Variants", "Type": "Imc", "DefaultSettings": 1, "Options": [ { "Name": "V" } ] }
              ] }
            """;
        var c = Wardrobe.Core.Formats.Penumbra.PenumbraContentsReader.Parse(System.Text.Encoding.UTF8.GetBytes(json), new ModId("x"));

        Assert.Equal(["Long"], c.DefaultSelections!["Len"]);
        Assert.Equal(["A", "C"], c.DefaultSelections["Extras"]);
        Assert.Equal(["First"], c.DefaultSelections["Plain"]);
        Assert.Equal(["V"], c.DefaultSelections["Variants"]);
        Assert.Empty(c.ImcGroups); // no item to change
    }
}

public sealed class ConflictAnalyzerTests
{
    private static readonly CollectionInfo Coll = new(new CollectionId(Guid.NewGuid()), "Self");
    private static readonly Dictionary<ModId, IReadOnlyList<ProtectionKind>> None = new();

    private static EnabledMod M(string id, ModSettings s, params string[] paths) => new(new ModId(id), id, s, Fixtures.Contents(id, paths));

    [Fact]
    public void Finds_pairs_winners_ties_and_fully_hidden_mods()
    {
        var report = ConflictAnalyzer.Analyze(Coll,
        [
            M("Big", Fixtures.On(10), Fixtures.Top, Fixtures.TopTex, Fixtures.Dwn),
            M("Covered", Fixtures.On(2), Fixtures.Top),            // loses its only file
            M("TieA", Fixtures.On(5), Fixtures.Glv),
            M("TieB", Fixtures.On(5), Fixtures.Glv),
            M("Alone", Fixtures.On(99), Fixtures.Unrelated),
            M("Off", Fixtures.Off(50), Fixtures.Top),               // disabled: ignored
            new EnabledMod(new ModId("New"), "New", Fixtures.On(1), null),
        ], new Dictionary<ModId, IReadOnlyList<ProtectionKind>> { [new ModId("Covered")] = [ProtectionKind.Protected] });

        Assert.Equal(2, report.Pairs.Count);
        Assert.Equal(PairWinner.Tie, report.Pairs[0].Winner); // ties first
        var big = report.Pairs.Single(p => p.Winner != PairWinner.Tie);
        Assert.Equal(("Big", "Covered", 1), (big.WinnerName, big.LoserName, big.SharedCount));
        Assert.Equal(["Covered"], report.FullyHidden.Select(m => m.Name));
        Assert.Single(report.ProtectedOverridden);
        Assert.Contains("protected", report.Recommend(big));
        Assert.Equal(ModConflictState.Undecided, report.Mods.Single(m => m.Name == "TieA").State);
        Assert.Equal((3, 1, 0), (report.Mods.Single(m => m.Name == "Big").ActivePaths, report.Mods.Single(m => m.Name == "Big").Won, report.Mods.Single(m => m.Name == "Big").Lost));
        Assert.DoesNotContain(report.Mods, m => m.Name is "Alone" or "Off");
        Assert.Equal(["New"], report.NotAnalysed);
    }

    [Fact]
    public void Three_mods_on_one_file_count_once_per_mod()
    {
        var report = ConflictAnalyzer.Analyze(Coll, [M("A", Fixtures.On(1), Fixtures.Top), M("B", Fixtures.On(2), Fixtures.Top), M("C", Fixtures.On(3), Fixtures.Top, Fixtures.Dwn)], None);
        Assert.Equal(3, report.Pairs.Count);
        var c = report.Mods.Single(m => m.Name == "C");
        Assert.Equal((1, 0, ModConflictState.Wins), (c.Won, c.Lost, c.State));
        Assert.Equal(2, report.FullyHidden.Count());
        Assert.Contains("exactly the same files", report.Recommend(report.Pairs.Single(p => p.NameA == "A" && p.NameB == "B" || p.NameA == "B" && p.NameB == "A")), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Body_files_and_selected_options_are_respected()
    {
        var withOptions = new EnabledMod(new ModId("Opt"), "Opt", Fixtures.On(1, new Dictionary<string, IReadOnlyList<string>> { ["Skin"] = ["No"] }),
            Fixtures.Contents("Opt", [Fixtures.Top], ("Skin", "Yes", [Fixtures.Skin]), ("Skin", "No", [])));
        var report = ConflictAnalyzer.Analyze(Coll, [withOptions, M("Body", Fixtures.On(9), Fixtures.Skin), M("Shirt", Fixtures.On(0), Fixtures.Top, Fixtures.Skin)], None);

        Assert.DoesNotContain(report.Pairs, p => (p.NameA, p.NameB) is ("Opt", "Body") or ("Body", "Opt")); // unselected option
        var bodyShirt = report.Pairs.Single(p => p.SharedPaths.Contains(Fixtures.Skin));
        Assert.Equal(1, bodyShirt.SharedDependencyCount);
    }
}

public sealed class ConflictServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Analyses_the_live_collection_and_asks_the_engine_who_shows()
    {
        var engine = new FakeEngine
        {
            Caps = new EngineCapabilitySetBuilder().Supported(EngineCapability.EnumerateMods).Supported(EngineCapability.ReadModSettings)
                .Supported(EngineCapability.ReadCollectionAssignments).Supported(EngineCapability.ResolvePath).Build(),
        };
        var store = new MemoryPriorityStore();
        var coll = engine.LocalCollection!.Id;
        foreach (var id in new[] { "A", "B" })
        {
            engine.InstalledMods[new ModId(id)] = id;
            store.Stored[new ModId(id)] = Fixtures.Contents(id, [Fixtures.Top]);
            engine.SettingsStore[(coll, new ModId(id))] = Fixtures.On(4);
        }

        engine.Resolve = path => $"G:/Mods/B/files/x.mdl"; // Penumbra picked B for the tie
        using var lib = new ModLibraryService(engine);
        await lib.RefreshAsync(Ct);
        var service = new SmartPriorityService(engine, lib, store, store, TimeSpan.Zero);

        var (report, error) = await service.AnalyzeCollectionAsync(Ct);
        Assert.Null(error);
        var pair = Assert.Single(report!.Pairs);
        Assert.Equal(PairWinner.Tie, pair.Winner);
        Assert.Equal(new ModId("B"), await service.ActualWinnerAsync(pair, Ct));

        engine.Resolve = null; // not redirected: the engine cannot tell
        Assert.Null(await service.ActualWinnerAsync(pair, Ct));
    }
}
