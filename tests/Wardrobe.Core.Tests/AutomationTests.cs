using Wardrobe.Contracts.Automation;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Imports;
using Wardrobe.Contracts.Library;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Contracts.Profiles;
using Wardrobe.Core.Automation;
using Wardrobe.Core.Imports;
using Wardrobe.Core.Library;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Profiles;

namespace Wardrobe.Core.Tests;

internal sealed class FakeGameState : IGameStateSource
{
    public uint CurrentJob { get; set; }
    public (string Name, uint WorldId)? Character { get; set; } = ("Miqo Te", 40);
    public GameBlock Blocks { get; set; }

    public event Action<uint>? JobChanged;
    public event Action? LoggedIn;
    public event Action? TerritoryChanged;
    public event Action? BlocksChanged;

    public void SwitchTo(uint job)
    {
        CurrentJob = job;
        JobChanged?.Invoke(job);
    }

    public void Login(uint job)
    {
        CurrentJob = job;
        LoggedIn?.Invoke();
    }

    public void Zone() => TerritoryChanged?.Invoke();

    public void Set(GameBlock blocks)
    {
        Blocks = blocks;
        BlocksChanged?.Invoke();
    }
}

internal sealed class MemoryAutomation : IAutomationStore
{
    public readonly List<AutomationRule> All = [];
    private long next = 1;

    public Task<IReadOnlyList<AutomationRule>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AutomationRule>>(All.ToList());

    public Task<long> SaveAsync(AutomationRule rule, CancellationToken ct = default)
    {
        var r = rule.Id == 0 ? rule with { Id = next++ } : rule;
        All.RemoveAll(x => x.Id == r.Id);
        All.Add(r);
        return Task.FromResult(r.Id);
    }

    public Task DeleteAsync(long id, CancellationToken ct = default)
    {
        All.RemoveAll(x => x.Id == id);
        return Task.CompletedTask;
    }
}

internal sealed class FakeJobs : IJobCatalog
{
    public const uint Pld = 19, War = 21, Drk = 32, Whm = 24, Blm = 25, Crp = 8, Bsm = 9, Btn = 17;

    public IReadOnlyList<GameJob> Jobs { get; } =
    [
        new(Pld, "PLD", "paladin", JobGroup.Tank, 1, 0), new(War, "WAR", "warrior", JobGroup.Tank, 2, 0), new(Drk, "DRK", "dark knight", JobGroup.Tank, 3, 0),
        new(Whm, "WHM", "white mage", JobGroup.Healer, 1, 0), new(Blm, "BLM", "black mage", JobGroup.MagicalRanged, 1, 0),
        new(Crp, "CRP", "carpenter", JobGroup.Crafter, 1, 0), new(Bsm, "BSM", "blacksmith", JobGroup.Crafter, 2, 0),
        new(Btn, "BTN", "botanist", JobGroup.Gatherer, 1, 0),
    ];

    /// <summary>Row 1 = every job; row 59 = tanks (as in the game's ClassJobCategory).</summary>
    public IReadOnlySet<uint> JobsInCategory(uint category) => category switch
    {
        1 => Jobs.Select(j => j.Id).ToHashSet(),
        59 => new HashSet<uint> { Pld, War, Drk },
        _ => new HashSet<uint>(),
    };
}

internal sealed class FakeGlamourerAutomation : IGlamourerAutomationSource
{
    public List<GlamourerAutomationSet> Sets = [];
    public IReadOnlyList<GlamourerAutomationSet> Read() => Sets;
}

internal sealed class CollectingNotifier : IUserNotifier
{
    public readonly List<string> Notices = [];
    public void Notify(string title, string content, NoticeKind kind) => Notices.Add(content);
}

public sealed class AutomationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly CurrentCharacter Me = new(42, "Miqo Te", "Lich");

    private sealed record Rig(FakeEngine Engine, ModLibraryService Library, CategoryIndex Index, LibrarySyncService Sync, OutfitService Outfits,
        MemoryOutfitStore OutfitStore, ProfileService Profiles, MemoryProfiles ProfileStore, FixedCharacter Character, FakeGameState Game,
        MemoryAutomation Store, AutomationService Automation, FakeGlamourerAutomation GlamourerAutomation, OutfitTests.FakeGlamourer Glamourer,
        CollectingNotifier Notifier) : IDisposable
    {
        public CollectionId Coll => Engine.LocalCollection!.Id;

        public bool On(string mod) => Engine.SettingsStore.TryGetValue((Coll, new ModId(mod)), out var s) && s.Enabled;

        public async Task Settle()
        {
            for (var i = 0; i < 10; i++)
            {
                await Automation.Current;
                if (Automation.Current.IsCompleted)
                    return;
            }
        }

        public async Task<long> Outfit(string name, params string[] mods)
        {
            var id = await OutfitStore.SaveAsync(new Outfit(0, name,
                mods.Select(m => new OutfitMod(new ModId(m), m, new Dictionary<string, IReadOnlyList<string>>())).ToList(),
                OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now), Ct);
            await Outfits.ReloadAsync(Ct);
            return id;
        }

        public Task<long> Rule(long outfit, long? profile, bool replace = false, bool enabled = true, bool login = true, bool combat = true, bool manual = true,
            params uint[] jobs)
            => Automation.SaveRuleAsync(new AutomationRule(0, outfit, profile, AutomationTrigger.Job, jobs, enabled, login, combat, manual, 0,
                DateTimeOffset.Now, DateTimeOffset.Now), replace, Ct);

        public void Dispose()
        {
            Automation.Dispose();
            Index.Dispose();
            Sync.Dispose();
            Library.Dispose();
        }
    }

    /// <summary>Mods TankTop, CasterRobe, CrafterApron, OldShirt (on). Mod-only outfits, so Glamourer is not involved.</summary>
    private static async Task<Rig> Create(bool analysed = false)
    {
        var engine = new FakeEngine
        {
            Caps = new EngineCapabilitySetBuilder()
                .Supported(EngineCapability.EnumerateMods).Supported(EngineCapability.ReadModSettings)
                .Supported(EngineCapability.SetModEnabled).Supported(EngineCapability.SetModOptions)
                .Supported(EngineCapability.ReadCollectionAssignments).Build(),
        };
        foreach (var m in new[] { "TankTop", "CasterRobe", "CrafterApron", "OldShirt" })
            engine.InstalledMods[new ModId(m)] = m;
        await engine.SetEnabledAsync(engine.LocalCollection!.Id, new ModId("OldShirt"), true, Ct);
        engine.SetEnabledCalls.Clear();

        var store = new RecordingStore();
        if (analysed)
            await store.SaveAnalysesAsync([.. engine.InstalledMods.Keys.Select(m => OutfitTests.A(m.Directory, "clothing/tops"))], Ct);
        var lib = new ModLibraryService(engine);
        await lib.RefreshAsync(Ct);
        var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, store));
        var index = new CategoryIndex(store, sync);
        await index.ReloadAsync(Ct);
        var profileStore = new MemoryProfiles();
        var character = new FixedCharacter(Me);
        var profiles = new ProfileService(profileStore, character, lib, index);
        await profiles.ReloadAsync(Ct);
        var outfitStore = new MemoryOutfitStore();
        var glam = new OutfitTests.FakeGlamourer();
        var outfits = new OutfitService(engine, lib, index, outfitStore, glam);
        var game = new FakeGameState { CurrentJob = FakeJobs.Pld };
        var automationStore = new MemoryAutomation();
        var glamAutomation = new FakeGlamourerAutomation();
        var notifier = new CollectingNotifier();
        var automation = new AutomationService(automationStore, new DownloadWatcherTests.MemoryHistory(), outfits, profiles, game, new FakeJobs(), glam, glamAutomation,
            notifier);
        await automation.LoadAsync(Ct);
        return new Rig(engine, lib, index, sync, outfits, outfitStore, profiles, profileStore, character, game, automationStore, automation, glamAutomation,
            glam, notifier);
    }

    [Fact]
    public async Task Switching_to_an_assigned_job_wears_its_outfit()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        await rig.Rule(tank, null, jobs: [FakeJobs.Pld, FakeJobs.War]);

        rig.Game.SwitchTo(FakeJobs.War);
        await rig.Settle();

        Assert.True(rig.On("TankTop"));
        Assert.Equal(tank, rig.Automation.LastAutomatedOutfitId);
        Assert.Contains("Tank look", rig.Automation.Status!.Text);
        Assert.False(rig.Automation.Status.IsError);
        Assert.NotNull(rig.Outfits.LastApply); // the normal Undo still works
    }

    [Fact]
    public async Task One_rule_covers_several_jobs_and_unassigned_jobs_keep_the_current_look()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        await rig.Rule(tank, null, jobs: [FakeJobs.Pld, FakeJobs.War, FakeJobs.Drk]);

        rig.Game.SwitchTo(FakeJobs.Drk);
        await rig.Settle();
        Assert.True(rig.On("TankTop"));

        rig.Engine.SetEnabledCalls.Clear();
        rig.Game.SwitchTo(FakeJobs.Blm);
        await rig.Settle();
        Assert.Empty(rig.Engine.SetEnabledCalls);
        Assert.True(rig.On("TankTop"));
        Assert.Contains("no outfit", rig.Automation.Status!.Text);
    }

    [Fact]
    public async Task The_same_job_reported_twice_is_handled_once()
    {
        using var rig = await Create();
        var caster = await rig.Outfit("Caster", "CasterRobe");
        await rig.Rule(caster, null, jobs: [FakeJobs.Blm]);

        rig.Game.SwitchTo(FakeJobs.Blm);
        await rig.Settle();
        rig.Engine.SetEnabledCalls.Clear();
        rig.Game.SwitchTo(FakeJobs.Blm);
        await rig.Settle();

        Assert.Empty(rig.Engine.SetEnabledCalls);
    }

    [Fact]
    public async Task Rapid_switching_while_loading_applies_only_the_newest_job()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        var caster = await rig.Outfit("Caster", "CasterRobe");
        await rig.Rule(tank, null, jobs: [FakeJobs.War]);
        await rig.Rule(caster, null, jobs: [FakeJobs.Blm]);

        rig.Game.Set(GameBlock.BetweenAreas);
        rig.Game.SwitchTo(FakeJobs.War);
        rig.Game.SwitchTo(FakeJobs.Blm);
        await rig.Settle();
        Assert.False(rig.On("TankTop"));
        Assert.False(rig.On("CasterRobe"));
        Assert.True(rig.Automation.HasPending);

        rig.Game.Set(GameBlock.None);
        await rig.Settle();
        Assert.False(rig.On("TankTop"));
        Assert.True(rig.On("CasterRobe"));
        Assert.False(rig.Automation.HasPending);
    }

    [Fact]
    public async Task Combat_defers_the_change_until_it_ends_unless_the_rule_says_otherwise()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        var caster = await rig.Outfit("Caster", "CasterRobe");
        await rig.Rule(tank, null, jobs: [FakeJobs.War]);
        await rig.Rule(caster, null, combat: false, jobs: [FakeJobs.Blm]);

        rig.Game.Set(GameBlock.Combat);
        rig.Game.SwitchTo(FakeJobs.War);
        await rig.Settle();
        Assert.False(rig.On("TankTop"));
        Assert.Contains("combat", rig.Automation.Status!.Text);

        rig.Game.Set(GameBlock.None);
        await rig.Settle();
        Assert.True(rig.On("TankTop"));

        rig.Game.Set(GameBlock.Combat);
        rig.Game.SwitchTo(FakeJobs.Blm);
        await rig.Settle();
        Assert.True(rig.On("CasterRobe"));
    }

    [Fact]
    public async Task Login_applies_the_current_job_once_the_character_is_ready_when_the_rule_allows_it()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        var caster = await rig.Outfit("Caster", "CasterRobe");
        await rig.Rule(tank, null, jobs: [FakeJobs.War]);
        await rig.Rule(caster, null, login: false, jobs: [FakeJobs.Blm]);

        rig.Game.Set(GameBlock.NotLoggedIn);
        rig.Game.Login(FakeJobs.War);
        rig.Game.SwitchTo(FakeJobs.War); // the game reports the job during login
        await rig.Settle();
        Assert.False(rig.On("TankTop"));

        rig.Game.Set(GameBlock.None);
        await rig.Settle();
        Assert.True(rig.On("TankTop"));

        rig.Game.Set(GameBlock.NotLoggedIn);
        rig.Game.Login(FakeJobs.Blm);
        rig.Game.Set(GameBlock.None);
        await rig.Settle();
        Assert.False(rig.On("CasterRobe"));
        Assert.Contains("not applied on login", rig.Automation.Status!.Text);
    }

    [Fact]
    public async Task A_job_change_while_the_login_outfit_still_waits_counts_as_a_change()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        var caster = await rig.Outfit("Caster", "CasterRobe");
        await rig.Rule(tank, null, jobs: [FakeJobs.War]);
        await rig.Rule(caster, null, login: false, jobs: [FakeJobs.Blm]);

        rig.Game.Set(GameBlock.Combat); // ready, but the login outfit waits
        rig.Game.Login(FakeJobs.War);
        await rig.Settle();
        rig.Game.SwitchTo(FakeJobs.Blm);
        rig.Game.Set(GameBlock.None);
        await rig.Settle();

        Assert.False(rig.On("TankTop"));
        Assert.True(rig.On("CasterRobe")); // a real change: "not on login" does not apply
    }

    [Fact]
    public async Task An_outfit_covered_by_another_mod_is_put_on_again()
    {
        using var rig = await Create(analysed: true);
        var tank = await rig.Outfit("Tank look", "TankTop");
        await rig.Rule(tank, null, jobs: [FakeJobs.War]);
        rig.Game.SwitchTo(FakeJobs.War);
        await rig.Settle();
        Assert.True(rig.On("TankTop"));
        rig.Automation.Resume();
        await rig.Settle();
        Assert.Contains("already wearing", rig.Automation.Status!.Text);

        await rig.Engine.SetEnabledAsync(rig.Coll, new ModId("CasterRobe"), true, Ct); // on top of it, e.g. by another job's outfit
        await rig.Library.RefreshAsync(Ct);
        rig.Automation.Resume();
        await rig.Settle();
        Assert.False(rig.On("CasterRobe"));
        Assert.DoesNotContain("already wearing", rig.Automation.Status!.Text);
    }

    [Fact]
    public async Task Logging_in_before_the_outfit_list_was_read_still_wears_the_jobs_outfit()
    {
        using var rig = await Create();
        // Saved in an earlier session: in the store, but Wardrobe has not read its outfit list yet (the Outfits tab was never opened).
        var tank = await rig.OutfitStore.SaveAsync(new Outfit(0, "Tank look", [new OutfitMod(new ModId("TankTop"), "TankTop", new Dictionary<string, IReadOnlyList<string>>())],
            OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now), Ct);
        Assert.Empty(rig.Outfits.Outfits);
        await rig.Rule(tank, null, jobs: [FakeJobs.War]);

        rig.Game.Set(GameBlock.NotLoggedIn);
        rig.Game.Login(FakeJobs.War);
        rig.Game.Set(GameBlock.None);
        await rig.Settle();

        Assert.True(rig.On("TankTop"));
        Assert.False(rig.Automation.Status!.IsError);
        Assert.Contains("Tank look", rig.Automation.Status.Text);
    }

    [Fact]
    public async Task An_outfit_with_missing_mods_is_not_applied_and_the_reason_is_shown()
    {
        using var rig = await Create();
        var broken = await rig.Outfit("Broken", "CasterRobe", "NotInstalled");
        await rig.Rule(broken, null, jobs: [FakeJobs.Blm]);

        rig.Game.SwitchTo(FakeJobs.Blm);
        await rig.Settle();

        Assert.False(rig.On("CasterRobe"));
        Assert.True(rig.Automation.Status!.IsError);
        Assert.Contains("not installed", rig.Automation.Status.Text);
        Assert.Single(rig.Notifier.Notices);
    }

    [Fact]
    public async Task A_manual_outfit_lasts_until_the_next_job_change_and_survives_zone_changes_when_respected()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        var other = await rig.Outfit("Casual", "CrafterApron");
        await rig.Rule(tank, null, jobs: [FakeJobs.War]);
        rig.Game.SwitchTo(FakeJobs.War);
        await rig.Settle();

        rig.Automation.NoteManualWear(other);
        rig.Engine.SetEnabledCalls.Clear();
        rig.Game.Zone();
        await rig.Settle();
        Assert.Empty(rig.Engine.SetEnabledCalls);
        Assert.Equal(other, rig.Automation.ManualOutfitId);

        rig.Game.SwitchTo(FakeJobs.Blm);
        Assert.Null(rig.Automation.ManualOutfitId);
    }

    [Fact]
    public async Task Wearing_by_hand_drops_an_older_waiting_outfit_but_not_a_newer_job_change()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        await rig.Rule(tank, null, jobs: [FakeJobs.War]);
        rig.Game.Blocks = GameBlock.Combat;
        rig.Game.SwitchTo(FakeJobs.War);
        await rig.Settle();
        Assert.True(rig.Automation.HasPending);
        rig.Automation.NoteManualWear(99, rig.Automation.Pending!.Since.AddSeconds(-1)); // the job changed after the user pressed Wear This
        Assert.True(rig.Automation.HasPending);
        rig.Automation.NoteManualWear(99, rig.Automation.Pending!.Since.AddSeconds(1));
        Assert.False(rig.Automation.HasPending);
    }

    [Fact]
    public async Task Undoing_the_automated_outfit_by_hand_leaves_nothing_to_restore_later()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        await rig.Rule(tank, null, jobs: [FakeJobs.War]);
        rig.Game.SwitchTo(FakeJobs.War);
        await rig.Settle();
        Assert.NotNull(rig.Automation.Baseline);
        await rig.Outfits.UndoAsync(Ct);
        Assert.Null(rig.Automation.Baseline);
    }

    [Fact]
    public async Task A_rule_that_does_not_respect_manual_outfits_puts_its_outfit_back_after_a_zone_change()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        await rig.Rule(tank, null, manual: false, jobs: [FakeJobs.War]);
        rig.Game.SwitchTo(FakeJobs.War);
        await rig.Settle();

        await rig.Engine.SetEnabledAsync(rig.Coll, new ModId("TankTop"), false, Ct); // the user wore something else by hand
        await rig.Library.RefreshAsync(Ct); // Penumbra reports the change
        rig.Automation.NoteManualWear(999);
        rig.Game.Zone();
        await rig.Settle();

        Assert.True(rig.On("TankTop"));
        Assert.Null(rig.Automation.ManualOutfitId);
    }

    [Fact]
    public async Task Resume_wears_the_current_jobs_outfit_and_pause_stops_automation()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        await rig.Rule(tank, null, jobs: [FakeJobs.War]);
        await rig.Automation.SaveSettingsAsync(new AutomationSettings(Paused: true), Ct);

        rig.Game.SwitchTo(FakeJobs.War);
        await rig.Settle();
        Assert.False(rig.On("TankTop"));

        await rig.Automation.SaveSettingsAsync(new AutomationSettings(), Ct);
        rig.Automation.Resume();
        await rig.Settle();
        Assert.True(rig.On("TankTop"));
    }

    [Fact]
    public async Task A_job_belongs_to_one_outfit_per_profile_and_replacing_asks_first()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        var caster = await rig.Outfit("Caster", "CasterRobe");
        var first = await rig.Rule(tank, null, jobs: [FakeJobs.War, FakeJobs.Blm]);

        var candidate = new AutomationRule(0, caster, null, AutomationTrigger.Job, [FakeJobs.Blm], true, true, true, true, 0, DateTimeOffset.Now, DateTimeOffset.Now);
        var conflict = Assert.Single(rig.Automation.Conflicts(candidate));
        Assert.Equal((FakeJobs.Blm, first), (conflict.Job, conflict.Rule.Id));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Automation.SaveRuleAsync(candidate, replace: false, Ct));
        Assert.Contains("Black Mage", ex.Message);
        Assert.Single(rig.Automation.Rules); // nothing changed

        await rig.Automation.SaveRuleAsync(candidate, replace: true, Ct);
        Assert.Equal([FakeJobs.War], rig.Automation.Rules.Single(r => r.OutfitId == tank).JobIds);
        Assert.Equal([FakeJobs.Blm], rig.Automation.Rules.Single(r => r.OutfitId == caster).JobIds);

        // Taking the last job removes the other rule; a disabled rule never conflicts.
        await rig.Rule(caster, null, replace: true, jobs: [FakeJobs.War, FakeJobs.Blm]);
        Assert.DoesNotContain(rig.Automation.Rules, r => r.OutfitId == tank);
        Assert.Empty(rig.Automation.Conflicts(candidate with { OutfitId = tank, Enabled = false }));
    }

    [Fact]
    public async Task Profile_rules_win_over_shared_rules_and_never_apply_to_another_character()
    {
        using var rig = await Create();
        var mine = await rig.ProfileStore.SaveAsync(new CharacterProfile(0, "Me", Me.ContentId, Me.Name, Me.World, null, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now), Ct);
        var alt = await rig.ProfileStore.SaveAsync(new CharacterProfile(0, "Alt", 7, "Alt Char", "Lich", null, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now), Ct);
        await rig.Profiles.ReloadAsync(Ct);
        var tank = await rig.Outfit("Tank look", "TankTop");
        var caster = await rig.Outfit("Caster", "CasterRobe");
        var apron = await rig.Outfit("Apron", "CrafterApron");
        await rig.Rule(tank, null, jobs: [FakeJobs.War]);   // every character
        await rig.Rule(caster, mine, jobs: [FakeJobs.War]); // mine: wins (different scope, so no conflict)
        await rig.Rule(apron, alt, jobs: [FakeJobs.Blm]);   // the alt's only

        Assert.Equal(caster, rig.Automation.RuleFor(FakeJobs.War, mine)!.OutfitId);
        Assert.Equal(tank, rig.Automation.RuleFor(FakeJobs.War, alt)!.OutfitId);
        Assert.Null(rig.Automation.RuleFor(FakeJobs.Blm, mine));

        rig.Game.SwitchTo(FakeJobs.War);
        await rig.Settle();
        Assert.True(rig.On("CasterRobe"));
        Assert.False(rig.On("TankTop"));

        rig.Game.SwitchTo(FakeJobs.Blm);
        await rig.Settle();
        Assert.False(rig.On("CrafterApron"));
    }

    [Fact]
    public async Task Disabled_rules_are_kept_but_never_fire()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        await rig.Rule(tank, null, enabled: false, jobs: [FakeJobs.War]);

        rig.Game.SwitchTo(FakeJobs.War);
        await rig.Settle();

        Assert.False(rig.On("TankTop"));
        Assert.Single(rig.Automation.Rules);
    }

    [Fact]
    public async Task Fallback_can_wear_a_default_outfit_or_restore_the_look_from_before_automation()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        var apron = await rig.Outfit("Apron", "CrafterApron");
        await rig.Rule(tank, null, jobs: [FakeJobs.War]);

        await rig.Automation.SaveSettingsAsync(new AutomationSettings(Fallback: AutomationFallback.DefaultOutfit, DefaultOutfitId: apron), Ct);
        rig.Game.SwitchTo(FakeJobs.Btn);
        await rig.Settle();
        Assert.True(rig.On("CrafterApron"));

        await rig.Engine.SetEnabledAsync(rig.Coll, new ModId("CrafterApron"), false, Ct);
        await rig.Automation.SaveSettingsAsync(new AutomationSettings(Fallback: AutomationFallback.RestoreBefore), Ct);
        rig.Game.SwitchTo(FakeJobs.War);
        await rig.Settle();
        Assert.True(rig.On("TankTop"));

        rig.Game.SwitchTo(FakeJobs.Blm);
        await rig.Settle();
        Assert.False(rig.On("TankTop")); // back to how it was before automation first changed it
        Assert.True(rig.On("OldShirt"));
        Assert.Null(rig.Automation.Baseline);
    }

    [Fact]
    public async Task Deleting_an_outfit_removes_its_rules_and_the_default_outfit_setting()
    {
        using var rig = await Create();
        var tank = await rig.Outfit("Tank look", "TankTop");
        var caster = await rig.Outfit("Caster", "CasterRobe");
        await rig.Rule(tank, null, jobs: [FakeJobs.War]);
        await rig.Rule(caster, null, jobs: [FakeJobs.Blm]);
        await rig.Automation.SaveSettingsAsync(new AutomationSettings(Fallback: AutomationFallback.DefaultOutfit, DefaultOutfitId: tank), Ct);

        await rig.Automation.RemoveForOutfitAsync(tank, Ct);

        Assert.Equal(caster, Assert.Single(rig.Automation.Rules).OutfitId);
        Assert.Null(rig.Automation.Settings.DefaultOutfitId);
        Assert.Equal(AutomationFallback.KeepCurrent, rig.Automation.Settings.Fallback);
    }

    [Fact]
    public async Task Settings_survive_a_reload()
    {
        using var rig = await Create();
        await rig.Automation.SaveSettingsAsync(new AutomationSettings(Enabled: false, Fallback: AutomationFallback.RestoreBefore), Ct);
        var history = new DownloadWatcherTests.MemoryHistory();
        await history.SetAsync(AutomationService.SettingsKey, """{"Enabled":false,"Paused":true,"Fallback":2,"DefaultOutfitId":null}""", Ct);
        using var again = new AutomationService(rig.Store, history, rig.Outfits, rig.Profiles, rig.Game, new FakeJobs());
        await again.LoadAsync(Ct);
        Assert.Equal(new AutomationSettings(false, true, AutomationFallback.RestoreBefore), again.Settings);
    }

    [Fact]
    public async Task Glamourer_automation_for_the_same_jobs_is_reported_and_its_reapply_is_never_fought()
    {
        using var rig = await Create();
        rig.GlamourerAutomation.Sets =
        [
            new GlamourerAutomationSet("Jobs", true, "Miqo Te", 40, [59]),
            new GlamourerAutomationSet("Off", false, "Miqo Te", 40, [1]),
            new GlamourerAutomationSet("Someone else", true, "Other Person", 40, [1]),
        ];
        var overlap = Assert.Single(rig.Automation.GlamourerOverlap([FakeJobs.War, FakeJobs.Blm]));
        Assert.Contains("\"Jobs\"", overlap);
        Assert.Contains("WAR", overlap);
        Assert.Empty(rig.Automation.GlamourerOverlap([FakeJobs.Blm]));

        var tank = await rig.Outfit("Tank look", "TankTop");
        await rig.Rule(tank, null, jobs: [FakeJobs.War]);
        rig.Game.SwitchTo(FakeJobs.War);
        await rig.Settle();
        rig.Engine.SetEnabledCalls.Clear();

        rig.Glamourer.RaiseAutomation();
        rig.Glamourer.RaiseAutomation();
        await rig.Settle();

        Assert.True(rig.Automation.GlamourerOverrode);
        Assert.Single(rig.Notifier.Notices); // warned once
        Assert.Empty(rig.Engine.SetEnabledCalls); // and nothing re-applied
        Assert.False(rig.Automation.HasPending);
    }
}

public sealed class JobTests
{
    [Theory]
    [InlineData(33u, 0, 0, false, JobGroup.Crafter)]
    [InlineData(32u, 0, 0, false, JobGroup.Gatherer)]
    [InlineData(30u, 1, 1, false, JobGroup.Tank)]      // Paladin
    [InlineData(30u, 1, 0, false, JobGroup.BaseClass)] // Gladiator
    [InlineData(31u, 4, 6, false, JobGroup.Healer)]    // White Mage
    [InlineData(30u, 2, 4, false, JobGroup.Melee)]     // Dragoon
    [InlineData(30u, 3, 5, false, JobGroup.PhysicalRanged)]
    [InlineData(31u, 3, 7, false, JobGroup.MagicalRanged)]
    [InlineData(31u, 3, 0, true, JobGroup.Limited)]    // Blue Mage
    public void Classify_groups_jobs_like_the_game(uint category, byte role, byte jobIndex, bool limited, JobGroup expected)
        => Assert.Equal(expected, JobGroups.Classify(category, role, jobIndex, limited));

    [Fact]
    public void Classify_skips_rows_that_are_not_classes() => Assert.Null(JobGroups.Classify(0, 0, 0, false));

    [Fact]
    public void Describe_names_whole_groups_and_shortens_long_lists()
    {
        var jobs = new FakeJobs().Jobs;
        Assert.Equal("BLM", Jobs.Describe([FakeJobs.Blm], jobs));
        Assert.Equal("PLD, DRK", Jobs.Describe([FakeJobs.Drk, FakeJobs.Pld], jobs));
        Assert.Equal("All crafters", Jobs.Describe([FakeJobs.Crp, FakeJobs.Bsm], jobs));
        Assert.Equal("All tanks, BLM", Jobs.Describe([FakeJobs.Pld, FakeJobs.War, FakeJobs.Drk, FakeJobs.Blm], jobs));
        Assert.Equal("4 jobs", Jobs.Describe([FakeJobs.Pld, FakeJobs.Whm, FakeJobs.Blm, FakeJobs.Btn], jobs, 3));
        Assert.Equal("no jobs", Jobs.Describe([], jobs));
    }

    [Fact]
    public void Glamourer_automation_file_is_read_without_guessing()
    {
        const string json = """
            {"Version":1,"Data":[
              {"Name":"Main","Enabled":true,"Priority":0,"Identifier":{"Type":"Player","PlayerName":"Miqo Te","HomeWorld":40},
               "Designs":[{"Design":"x","Type":"Equipment","Conditions":{"JobGroup":59}},{"Design":"y","Type":"Equipment"}]},
              {"Name":"Old","Enabled":false,"Designs":[]},
              "junk"
            ]}
            """;
        var sets = Jobs.ParseGlamourerAutomation(json);
        Assert.Equal(2, sets.Count);
        Assert.Equal(new uint[] { 59, 1 }, sets[0].JobGroups);
        Assert.Equal(("Miqo Te", 40u, true), (sets[0].PlayerName, sets[0].WorldId!.Value, sets[0].Enabled));
        Assert.False(sets[1].Enabled);
        Assert.Empty(Jobs.ParseGlamourerAutomation("""{"Version":1}"""));
    }
}
