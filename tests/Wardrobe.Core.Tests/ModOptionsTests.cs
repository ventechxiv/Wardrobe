using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Contracts.Priority;
using Wardrobe.Core.Engine;
using Wardrobe.Core.Library;
using Wardrobe.Core.Options;
using Wardrobe.Core.Priority;

namespace Wardrobe.Core.Tests;

public sealed class ModOptionsViewTests
{
    private static readonly ModId Shoes = new("Shoes");
    private static readonly ModOptionGroup Garter = new("Garter", OptionGroupType.Single, ["None", "Garter"]);
    private static readonly ModOptionGroup Extras = new("Extras", OptionGroupType.Multi, ["Bow", "Lace", "Heel"]);

    private static ModOptionsView Build(IReadOnlyList<ModOptionGroup> groups, ModSettings? settings,
        Dictionary<string, IReadOnlyList<string>>? defaults = null, bool alwaysOn = false)
        => ModOptions.Build(Shoes, null, groups, settings, defaults, alwaysOn);

    private static Dictionary<string, IReadOnlyList<string>> Sel(params (string Group, string[] Options)[] s)
        => s.ToDictionary(x => x.Group, x => (IReadOnlyList<string>)x.Options);

    [Fact]
    public void Keeps_the_authors_order_and_leaves_out_groups_without_a_choice()
    {
        var view = Build([Extras, new("Only", OptionGroupType.Single, ["One"]), new("Empty", OptionGroupType.Multi, []), Garter], null, Sel(("Extras", []), ("Garter", ["None"])));

        Assert.Equal(["Extras", "Garter"], view.Groups.Select(g => g.Name));
        Assert.Equal(["Bow", "Lace", "Heel"], view.Groups[0].Options);
        Assert.False(view.IsLong);
    }

    [Fact]
    public void Never_configured_shows_the_mods_defaults()
    {
        var view = Build([Garter, Extras], null, Sel(("Garter", ["Garter"]), ("Extras", ["Lace"])));

        Assert.False(view.Configured);
        Assert.Equal(["Garter"], view.Groups[0].Current);
        Assert.Equal(["Lace"], view.Groups[1].Current);
    }

    [Fact]
    public void Stored_choices_win_over_defaults_also_when_every_box_is_cleared()
    {
        var view = Build([Garter, Extras], Fixtures.On(0, Sel(("Garter", ["None"]), ("Extras", []))), Sel(("Garter", ["Garter"]), ("Extras", ["Lace"])));

        Assert.Equal(["None"], view.Groups[0].Current);
        Assert.Empty(view.Groups[1].Current!);
        Assert.True(view.Groups[1].Editable);
    }

    [Theory]
    [InlineData(OptionGroupType.Imc)]
    [InlineData(OptionGroupType.Combining)]
    [InlineData(OptionGroupType.Unknown)]
    public void Kinds_Wardrobe_cannot_follow_are_read_only(OptionGroupType type)
    {
        var view = Build([new("Parts", type, ["A", "B"])], Fixtures.On(0, Sel(("Parts", ["B"]))));

        Assert.False(view.Groups[0].Editable);
        Assert.Equal(["B"], view.Groups[0].Current);
    }

    [Fact]
    public void Duplicate_names_and_unknown_checkbox_defaults_are_read_only()
    {
        var view = Build([new("Twice", OptionGroupType.Single, ["A", "A"]), Extras], null);

        Assert.All(view.Groups, g => Assert.False(g.Editable));
    }

    [Fact]
    public void Toggle_keeps_the_other_boxes_and_can_clear_the_last_one()
    {
        var group = Build([Extras], Fixtures.On(0, Sel(("Extras", ["Heel"])))).Groups[0];

        Assert.Equal(["Bow", "Heel"], ModOptions.Toggle(group, "Bow", true));
        Assert.Empty(ModOptions.Toggle(group, "Heel", false));
    }

    [Fact]
    public void Outfit_line_names_outfits_with_other_options_but_not_for_always_on_mods()
    {
        Outfit Outfit(string name, string garter, LookParts? parts = null) => new(1, name, [new OutfitMod(Shoes, "Shoes", Sel(("Garter", [garter])))], [], null, null, null,
            DateTimeOffset.Now, DateTimeOffset.Now, Snapshot: parts is { } p ? new OutfitSnapshot(CaptureMode.CompleteOutfit, p, null, [], null) : null);
        Outfit[] outfits = [Outfit("Same", "None"), Outfit("Different", "Garter"), Outfit("No options saved", "Garter", LookParts.EnabledMods)];
        var settings = Fixtures.On(0, Sel(("Garter", ["None"])));

        Assert.Equal(["Different"], ModOptions.OutfitsWithOtherOptions(outfits, Build([Garter], settings)));
        Assert.Empty(ModOptions.OutfitsWithOtherOptions(outfits, Build([Garter], settings, alwaysOn: true)));
    }
}

public sealed class ModOptionsServiceTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ModId C = new("C"), A = new("A"), B = new("B");
    private readonly FakeEngine engine = new();
    private readonly MemoryPriorityStore store = new();
    private readonly ModLibraryService library;
    private readonly SmartPriorityService priority;
    private readonly ModOptionsService service;
    private readonly CollectionId self;

    public ModOptionsServiceTests()
    {
        engine.Caps = new EngineCapabilitySetBuilder()
            .Supported(EngineCapability.EnumerateMods).Supported(EngineCapability.ReadModSettings)
            .Supported(EngineCapability.SetModEnabled).Supported(EngineCapability.SetModPriority).Supported(EngineCapability.SetModOptions)
            .Supported(EngineCapability.SetModInheritance).Supported(EngineCapability.ReadCollectionAssignments)
            .Supported(EngineCapability.ReadModOptions).Supported(EngineCapability.Redraw).Build();
        self = engine.LocalCollection!.Id;

        // C always changes the gloves; its options add the top, the skin or the legs.
        Add(C, Fixtures.Contents("C", [Fixtures.Glv],
            ("Style", "Plain", []), ("Style", "Top", [Fixtures.Top]), ("Style", "Skin", [Fixtures.Skin]), ("Style", "Free", [Fixtures.Unrelated]),
            ("Extras", "Legs", [Fixtures.Dwn]), ("Extras", "Gloves", [Fixtures.GlvTex])));
        engine.OptionGroups[C] =
        [
            new("Style", OptionGroupType.Single, ["Plain", "Top", "Skin", "Free"]),
            new("Extras", OptionGroupType.Multi, ["Legs", "Gloves"]),
        ];
        Add(A, Fixtures.Contents("A", [Fixtures.Top]));
        Add(B, Fixtures.Contents("B", [Fixtures.Skin]));
        engine.SettingsStore[(self, C)] = Fixtures.On(5, Choices("Plain"));

        library = new ModLibraryService(engine);
        priority = new SmartPriorityService(engine, library, store, store, TimeSpan.Zero);
        service = new ModOptionsService(engine, library, priority);
    }

    public void Dispose()
    {
        service.Dispose();
        library.Dispose();
    }

    private void Add(ModId id, ModContents contents)
    {
        engine.InstalledMods[id] = id.Directory;
        engine.Contents[id] = store.Stored[id] = contents;
    }

    private static Dictionary<string, IReadOnlyList<string>> Choices(string style, params string[] extras) => new() { ["Style"] = [style], ["Extras"] = extras };

    private ModSettings Now => engine.SettingsStore[(self, C)];

    private async Task<ModOptionsView> View()
    {
        for (var i = 0; i < 500; i++)
        {
            if (service.View(C) is { } v)
                return v;
            await Task.Delay(5, Ct);
        }

        throw new TimeoutException("The options did not load.");
    }

    [Fact]
    public async Task Options_that_could_not_be_read_are_read_again_when_penumbra_is_back()
    {
        engine.FailSettings = true;
        for (var i = 0; i < 500 && service.ViewProblem is null; i++)
        {
            Assert.Null(service.View(C));
            await Task.Delay(5, Ct);
        }

        Assert.NotNull(service.ViewProblem);
        engine.FailSettings = false;
        engine.RaiseHealth();
        Assert.Equal(C, (await View()).Mod);
    }

    private OptionGroupView Group(string name)
    {
        var s = engine.SettingsStore.GetValueOrDefault((self, C));
        return ModOptions.Build(C, engine.LocalCollection, engine.OptionGroups[C], s, engine.Contents[C].DefaultSelections, false).Groups.Single(g => g.Name == name);
    }

    private Task Pick(string style) => service.ChangeAsync(C, Group("Style"), [style], Ct);

    private void AssertUntouched()
    {
        Assert.Empty(engine.SetOptionsCalls);
        Assert.Empty(engine.SetPriorityCalls);
    }

    [Fact]
    public async Task Single_without_new_conflicts_applies_at_once_and_redraws()
    {
        await Pick("Free");

        Assert.Null(service.Pending);
        Assert.True(service.LastReport!.Ok);
        var call = Assert.Single(engine.SetOptionsCalls);
        Assert.Equal((C, "Style"), (call.Mod, call.Group));
        Assert.Equal(["Free"], call.Options);
        Assert.Equal(1, engine.Redraws);
        Assert.Empty(engine.SetEnabledCalls);
        Assert.Empty(engine.SetPriorityCalls);
        Assert.Empty(Now.SelectedOptions["Extras"]);
    }

    [Fact]
    public async Task Redraw_preference_is_respected()
    {
        await priority.SaveSettingsAsync(priority.Settings with { RedrawAfterChange = false }, Ct);
        await Pick("Free");

        Assert.True(service.LastReport!.Ok);
        Assert.Equal(0, engine.Redraws);
    }

    [Fact]
    public async Task Multi_sends_the_whole_group_and_clearing_every_box_sends_an_empty_list()
    {
        await service.ChangeAsync(C, Group("Extras"), ModOptions.Toggle(Group("Extras"), "Legs", true), Ct);
        await service.ChangeAsync(C, Group("Extras"), ModOptions.Toggle(Group("Extras"), "Gloves", true), Ct);
        Assert.Equal(["Legs", "Gloves"], Now.SelectedOptions["Extras"]);

        await service.ChangeAsync(C, Group("Extras"), [], Ct);
        Assert.Empty(Now.SelectedOptions["Extras"]);
        Assert.Empty(engine.SetOptionsCalls[^1].Options);
        Assert.True(service.LastReport!.Ok);
        Assert.Empty((await View()).Groups[1].Current!);
    }

    [Fact]
    public async Task The_current_choice_is_not_sent_again()
    {
        await Pick("Plain");
        AssertUntouched();
        Assert.Null(service.LastReport);
    }

    [Fact]
    public async Task Never_configured_saves_the_choice_without_turning_the_mod_on_and_undo_removes_the_settings()
    {
        engine.SettingsStore.Remove((self, C));
        engine.SettingsStore[(self, A)] = Fixtures.On(10);
        Assert.Equal(["Plain"], (await View()).Groups[0].Current);

        await Pick("Top");
        Assert.False(Now.Enabled);
        Assert.Null(service.Pending);
        Assert.Contains("Applies when the mod is on", service.LastReport!.Text);
        Assert.Equal(0, engine.Redraws);

        await service.UndoAsync(Ct);
        Assert.False(engine.SettingsStore.ContainsKey((self, C)));
    }

    [Fact]
    public async Task Mod_off_only_saves_even_when_it_would_conflict()
    {
        engine.SettingsStore[(self, C)] = new ModSettings(false, 0, Choices("Plain"), false, false);
        engine.SettingsStore[(self, A)] = Fixtures.On(10);

        await Pick("Top");

        Assert.Null(service.Pending);
        Assert.False(Now.Enabled);
        Assert.Equal(["Top"], Now.SelectedOptions["Style"]);
        Assert.Empty(engine.SetEnabledCalls);
    }

    [Fact]
    public async Task Inherited_settings_become_the_mods_own_and_undo_inherits_again()
    {
        var parent = Fixtures.On(5, Choices("Plain"), inherited: true);
        engine.ParentSettings[C] = engine.SettingsStore[(self, C)] = parent;
        Assert.True((await View()).Inherited);

        await Pick("Free");
        Assert.False(Now.Inherited);
        Assert.Same(parent, engine.ParentSettings[C]);

        await service.UndoAsync(Ct);
        Assert.True(Now.Inherited);
        Assert.Equal(["Plain"], Now.SelectedOptions["Style"]);
        Assert.Null(service.LastChange);
    }

    [Fact]
    public async Task Undo_of_inherited_settings_keeps_what_the_user_changed_since()
    {
        engine.ParentSettings[C] = engine.SettingsStore[(self, C)] = Fixtures.On(5, Choices("Plain"), inherited: true);
        await Pick("Free");
        engine.SettingsStore[(self, C)] = Now with { SelectedOptions = Choices("Free", "Legs") };

        await service.UndoAsync(Ct);

        Assert.False(Now.Inherited);
        Assert.Equal(["Plain"], Now.SelectedOptions["Style"]);
        Assert.Equal(["Legs"], Now.SelectedOptions["Extras"]);
        Assert.Contains("changed it since", service.LastReport!.Text);
    }

    [Fact]
    public async Task New_conflict_the_mod_already_wins_applies_at_once()
    {
        engine.SettingsStore[(self, A)] = Fixtures.On(1);
        await Pick("Top");

        Assert.Null(service.Pending);
        Assert.Equal(["Top"], Now.SelectedOptions["Style"]);
        Assert.Empty(engine.SetPriorityCalls);
    }

    [Theory]
    [InlineData(ProtectionKind.Protected)]
    [InlineData(ProtectionKind.AlwaysOn)]
    public async Task Taking_files_from_a_protected_mod_asks_first(ProtectionKind kind)
    {
        engine.SettingsStore[(self, A)] = Fixtures.On(1);
        await store.SetProtectionAsync(A, kind, true, Ct);

        await Pick("Top");

        Assert.Equal(OptionDecisionKind.AskTakesOver, service.Pending!.Decision.Kind);
        Assert.Equal(MakeWin.NotNeeded, service.Pending.Decision.MakeWin);
        Assert.Equal(["A"], service.Pending.Decision.TakenOver.Select(c => c.Name));
        AssertUntouched();

        await service.ConfirmAsync(makeWin: false, Ct);
        Assert.Equal(["Top"], Now.SelectedOptions["Style"]);
        Assert.Null(service.Pending);
    }

    [Fact]
    public async Task Taking_body_files_asks_first()
    {
        engine.SettingsStore[(self, B)] = Fixtures.On(1);
        await Pick("Skin");

        Assert.Equal(OptionDecisionKind.AskTakesOver, service.Pending!.Decision.Kind);
        Assert.NotEmpty(service.Pending.Decision.TakenOver.Single().SideEffects);
        AssertUntouched();
    }

    [Fact]
    public async Task Conflicts_the_mod_already_had_are_not_new()
    {
        // C ties with A on the top already; ticking an unrelated box must not ask about it.
        engine.SettingsStore[(self, C)] = Fixtures.On(5, Choices("Top"));
        engine.SettingsStore[(self, A)] = Fixtures.On(5);
        await service.ChangeAsync(C, Group("Extras"), ["Gloves"], Ct);

        Assert.Null(service.Pending);
        Assert.Equal(["Gloves"], Now.SelectedOptions["Extras"]);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(5)] // a tie
    public async Task Losing_or_tying_asks_and_cancel_changes_nothing(int other)
    {
        engine.SettingsStore[(self, A)] = Fixtures.On(other);
        await Pick("Top");

        Assert.Equal(OptionDecisionKind.AskLoses, service.Pending!.Decision.Kind);
        Assert.Equal(["A"], service.Pending.Decision.Lost.Select(c => c.Name));
        Assert.Equal(MakeWin.Available, service.Pending.Decision.MakeWin);

        service.Cancel();
        Assert.Null(service.Pending);
        AssertUntouched();
        Assert.Equal(["Plain"], Now.SelectedOptions["Style"]);
    }

    [Fact]
    public async Task Just_switch_leaves_the_priority_alone()
    {
        engine.SettingsStore[(self, A)] = Fixtures.On(10);
        await Pick("Top");
        await service.ConfirmAsync(makeWin: false, Ct);

        Assert.Equal(["Top"], Now.SelectedOptions["Style"]);
        Assert.Equal(5, Now.Priority);
        Assert.Empty(store.Transactions);
    }

    [Fact]
    public async Task Make_it_win_raises_the_priority_and_undo_puts_both_back()
    {
        engine.SettingsStore[(self, A)] = Fixtures.On(10);
        await Pick("Top");
        await service.ConfirmAsync(makeWin: true, Ct);

        Assert.True(service.LastReport!.Ok, service.LastReport.Text);
        Assert.Equal(["Top"], Now.SelectedOptions["Style"]);
        Assert.Equal(11, Now.Priority);
        Assert.Equal(1, engine.Redraws);

        await service.UndoAsync(Ct);
        Assert.Equal(["Plain"], Now.SelectedOptions["Style"]);
        Assert.Equal(5, Now.Priority);
        Assert.Equal(2, engine.Redraws);
        Assert.True(service.LastReport!.Ok, service.LastReport.Text);
        Assert.Null(service.LastChange);
    }

    [Fact]
    public async Task Make_it_win_on_inherited_settings_goes_back_to_inheriting()
    {
        engine.ParentSettings[C] = engine.SettingsStore[(self, C)] = Fixtures.On(5, Choices("Plain"), inherited: true);
        engine.SettingsStore[(self, A)] = Fixtures.On(10);
        await Pick("Top");
        await service.ConfirmAsync(makeWin: true, Ct);
        Assert.Equal((11, false), (Now.Priority, Now.Inherited));

        await service.UndoAsync(Ct);
        Assert.Equal((5, true), (Now.Priority, Now.Inherited));
    }

    [Fact]
    public async Task Undo_leaves_a_priority_changed_since_alone_and_says_so()
    {
        engine.SettingsStore[(self, A)] = Fixtures.On(10);
        await Pick("Top");
        await service.ConfirmAsync(makeWin: true, Ct);
        engine.SettingsStore[(self, C)] = Now with { Priority = 50 };

        await service.UndoAsync(Ct);

        Assert.Equal(50, Now.Priority);
        Assert.Equal(["Plain"], Now.SelectedOptions["Style"]);
        Assert.Contains("priority (now 50)", service.LastReport!.Text);
    }

    [Fact]
    public async Task Undo_leaves_an_option_changed_since_alone_and_says_so()
    {
        await Pick("Free");
        engine.SettingsStore[(self, C)] = Now with { SelectedOptions = Choices("Skin") };
        engine.SetOptionsCalls.Clear();

        await service.UndoAsync(Ct);

        Assert.Empty(engine.SetOptionsCalls);
        Assert.Equal(["Skin"], Now.SelectedOptions["Style"]);
        Assert.False(service.LastReport!.Ok);
        Assert.Contains("Style (now Skin)", service.LastReport.Text);
    }

    [Fact]
    public async Task A_protected_winner_needs_an_override_before_make_it_win()
    {
        engine.SettingsStore[(self, A)] = Fixtures.On(10);
        await store.SetProtectionAsync(A, ProtectionKind.AlwaysOn, true, Ct);
        await Pick("Top");
        Assert.Equal(MakeWin.NeedsOverride, service.Pending!.Decision.MakeWin);

        await service.OverrideProtectionAsync(Ct);
        Assert.Equal(MakeWin.Available, service.Pending!.Decision.MakeWin);
        AssertUntouched();

        await service.ConfirmAsync(makeWin: true, Ct);
        Assert.Equal(11, Now.Priority);
    }

    [Fact]
    public async Task Make_it_win_is_refused_while_blocked_or_with_smart_priority_off()
    {
        engine.SettingsStore[(self, A)] = Fixtures.On(10);
        await priority.SaveSettingsAsync(priority.Settings with { Enabled = false }, Ct);
        await Pick("Top");
        Assert.Equal(MakeWin.TurnedOff, service.Pending!.Decision.MakeWin);

        await service.ConfirmAsync(makeWin: true, Ct);
        Assert.False(service.LastReport!.Ok);
        AssertUntouched();
    }

    [Fact]
    public async Task A_stale_preview_is_not_applied()
    {
        engine.SettingsStore[(self, A)] = Fixtures.On(10);
        await Pick("Top");
        engine.SettingsStore[(self, A)] = Fixtures.On(20);

        await service.ConfirmAsync(makeWin: true, Ct);

        AssertUntouched();
        Assert.False(service.LastReport!.Ok);
        Assert.Contains("changed since the preview", service.LastReport.Text);
    }

    [Fact]
    public async Task A_choice_changed_in_Penumbra_after_it_was_shown_is_not_overwritten()
    {
        var shown = Group("Extras");
        engine.SettingsStore[(self, C)] = Fixtures.On(5, Choices("Plain", "Gloves"));

        await service.ChangeAsync(C, shown, ["Legs"], Ct);

        AssertUntouched();
        Assert.Contains("in the meantime", service.LastReport!.Text);
    }

    [Fact]
    public async Task A_character_switch_to_another_collection_after_the_question_applies_nothing()
    {
        engine.SettingsStore[(self, A)] = Fixtures.On(10);
        await Pick("Top");
        engine.LocalCollection = new CollectionInfo(new CollectionId(Guid.NewGuid()), "Other");

        await service.ConfirmAsync(makeWin: false, Ct);

        AssertUntouched();
        Assert.False(service.LastReport!.Ok);
    }

    [Fact]
    public async Task A_refusal_shows_the_reason_and_the_real_choice()
    {
        engine.OnSetOptions = () => EngineResult.Fail(EngineStatus.Failed, "TemporarySettingDisallowed");
        await Pick("Free");

        Assert.False(service.LastReport!.Ok);
        Assert.Contains("TemporarySettingDisallowed", service.LastReport.Text);
        Assert.Contains("still Plain", service.LastReport.Text);
        Assert.Null(service.LastChange);
        Assert.Equal(0, engine.Redraws);
    }

    [Fact]
    public async Task Temporary_settings_of_another_plugin_stop_the_change()
    {
        engine.SettingsStore[(self, C)] = Now with { Temporary = true };
        Assert.True((await View()).Temporary);
        await Pick("Free");

        AssertUntouched();
        Assert.Contains("temporary settings", service.LastReport!.Text);
    }

    [Fact]
    public async Task Files_that_cannot_be_read_ask_instead_of_claiming_no_conflict()
    {
        engine.Contents.Remove(C);
        store.Stored.Remove(C);
        await service.ChangeAsync(C, new OptionGroupView("Style", OptionGroupType.Single, engine.OptionGroups[C][0].Options, ["Plain"], null), ["Free"], Ct);

        Assert.Equal(OptionDecisionKind.AskUnknown, service.Pending!.Decision.Kind);
        AssertUntouched();
        await service.ConfirmAsync(makeWin: false, Ct);
        Assert.Equal(["Free"], Now.SelectedOptions["Style"]);
    }

    [Fact]
    public async Task Clicks_while_busy_are_ignored()
    {
        Task? second = null;
        engine.OnSetOptions = () =>
        {
            second ??= service.ChangeAsync(C, Group("Extras"), ["Legs"], Ct);
            return EngineResult.Ok();
        };
        await Pick("Free");
        await second!;

        Assert.Single(engine.SetOptionsCalls);
        Assert.False(service.IsBusy);
    }

    [Fact]
    public async Task The_view_follows_changes_made_in_Penumbra()
    {
        Assert.Equal(["Plain"], (await View()).Groups[0].Current);
        engine.SettingsStore[(self, C)] = Fixtures.On(5, Choices("Free"));
        engine.RaiseChanged(new ModChange(ModChangeKind.SettingsChanged, C, self, "Setting"));

        for (var i = 0; i < 500 && service.View(C)?.Groups[0].Current is not ["Free"]; i++)
            await Task.Delay(5, Ct);
        Assert.Equal(["Free"], service.View(C)!.Groups[0].Current);
    }
}
