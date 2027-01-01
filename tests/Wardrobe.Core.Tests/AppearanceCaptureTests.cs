using System.Text.Json.Nodes;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Library;
using Wardrobe.Core.Outfits;

namespace Wardrobe.Core.Tests;

/// <summary>Complete appearance capture: classification, detection, planning, Customize+/Simple Heels restore and undo, navigation.</summary>
public sealed class AppearanceCaptureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string HairFile = "chara/human/c1801/obj/hair/h0101/model/c1801h0101_hir.mdl";
    private const string OtherHairFile = "chara/human/c1801/obj/hair/h0102/model/c1801h0102_hir.mdl";
    private const string TopFile = "chara/equipment/e0100/model/c0201e0100_top.mdl";
    private const string BodyFile = "chara/human/c1801/obj/body/b0001/model/c1801b0001_top.mdl";
    private const string FaceFile = "chara/human/c1801/obj/face/f0001/model/c1801f0001_fac.mdl";
    private const string TailFile = "chara/human/c1801/obj/tail/t0001/model/c1801t0001_til.mdl";
    private const string EarringFile = "chara/accessory/a0001/model/c0201a0001_ear.mdl";

    // ───────────── classifier ─────────────

    [Theory]
    [InlineData(HairFile, AppearanceCategory.Hair)]
    [InlineData(TopFile, AppearanceCategory.Clothing)]
    [InlineData(BodyFile, AppearanceCategory.Body)]
    [InlineData(FaceFile, AppearanceCategory.Face)]
    [InlineData(TailFile, AppearanceCategory.RacialFeatures)]
    [InlineData(EarringFile, AppearanceCategory.Accessories)]
    public void Files_are_classified_by_what_they_change(string path, AppearanceCategory expected)
        => Assert.Equal(expected, AppearanceClassifier.Classify(path) & expected);

    [Fact]
    public void Names_and_metadata_add_what_files_cannot_show()
    {
        Assert.Equal(AppearanceCategory.NailsTeeth, AppearanceClassifier.FromName("Pointy Nails & Fangs"));
        Assert.Equal(AppearanceCategory.None, AppearanceClassifier.FromName("Summer Dress"));
        Assert.Equal(AppearanceCategory.BodyScaling | AppearanceCategory.Clothing, AppearanceClassifier.FromManipulations(["Rsp", "Eqdp"]));
        Assert.True(AppearanceClassifier.IsFoundation([BodyFile]));
        Assert.False(AppearanceClassifier.IsFoundation([BodyFile, TopFile]));
        Assert.Equal(AppearanceCategory.Hair, AppearanceClassifier.PrimaryGroup(AppearanceCategory.Hair | AppearanceCategory.Dependencies));
    }

    // ───────────── detector ─────────────

    private static async Task<(FakeEngine Engine, ModLibraryService Library)> Rig(params string[] enabled)
    {
        var engine = new FakeEngine
        {
            Caps = new EngineCapabilitySetBuilder()
                .Supported(EngineCapability.EnumerateMods).Supported(EngineCapability.ReadModSettings)
                .Supported(EngineCapability.ReadCollectionAssignments).Supported(EngineCapability.ReadLoadedResources).Build(),
        };
        foreach (var m in new[] { "Hair", "Top", "Body", "Tail", "Unused", "Eyes", "IrisShader" })
            engine.InstalledMods[new ModId(m)] = m;
        foreach (var m in enabled)
            await engine.SetEnabledAsync(engine.LocalCollection!.Id, new ModId(m), true, Ct);
        var lib = new ModLibraryService(engine);
        await lib.RefreshAsync(Ct);
        return (engine, lib);
    }

    [Fact]
    public async Task Mods_whose_files_the_character_loaded_are_verified_with_their_parts()
    {
        var (engine, lib) = await Rig("Hair", "Top", "Body", "Tail", "Unused");
        engine.Loaded =
        [
            new LoadedResource("x/hair.mdl", [HairFile], new ModId("Hair")),
            new LoadedResource("x/top.mdl", [TopFile], new ModId("Top")),
            new LoadedResource("x/body.mdl", [BodyFile], new ModId("Body")),
            new LoadedResource("x/tail.mdl", [TailFile], new ModId("Tail")),
            new LoadedResource("game", [FaceFile], null),
        ];

        var d = await new AppearanceDetector(engine, lib, null).DetectAsync(ct: Ct);

        Assert.True(d.FromCharacter);
        Assert.Equal((5, 1), (d.LoadedFiles, d.UnattributedFiles));
        Assert.DoesNotContain(d.Mods, m => m.Mod == new ModId("Unused")); // enabled but not on the character
        Assert.All(d.Mods, m => Assert.Equal(ModEvidence.Verified, m.Evidence));
        var body = d.Mods.Single(m => m.Mod == new ModId("Body"));
        Assert.True(body.Foundation);
        Assert.True((body.Categories & AppearanceCategory.Dependencies) != 0);

        // Clothing Only leaves hair, body and tail out; Appearance Only leaves the top out.
        Assert.Equal(["Top"], d.For(AppearanceCategory.Clothing).Select(m => m.Name));
        Assert.DoesNotContain(d.For(AppearanceCategory.AppearanceOnly), m => m.Name == "Top");
        Assert.Contains(d.For(AppearanceCategory.Hair | AppearanceCategory.Dependencies), m => m.Name == "Body");
    }

    private const string IrisMaterial = "chara/human/c0801/obj/face/f0101/material/mt_c0801f0101_iri_a.mtrl";
    private const string IrisShader = "shader/sm5/shpk/iris_aurora.shpk";

    [Fact]
    public async Task An_eye_mods_shader_framework_is_captured_with_the_look()
    {
        var (engine, lib) = await Rig("Eyes", "IrisShader");
        engine.Loaded =
        [
            new LoadedResource("x/eyes.mtrl", [IrisMaterial], new ModId("Eyes")),
            new LoadedResource("x/iris.shpk", [IrisShader], new ModId("IrisShader")),
        ];

        var d = await new AppearanceDetector(engine, lib, null).DetectAsync(ct: Ct);

        Assert.Equal(AppearanceCategory.Eyes, d.Mods.Single(m => m.Name == "Eyes").Categories);
        Assert.Equal(AppearanceCategory.Dependencies, d.Mods.Single(m => m.Name == "IrisShader").Categories);
        Assert.Contains(d.For(AppearanceCategory.CompleteAppearance), m => m.Name == "IrisShader");
        Assert.Contains(d.For(AppearanceCategory.AppearanceOnly), m => m.Name == "IrisShader");
        Assert.DoesNotContain(d.For(AppearanceCategory.Clothing), m => m.Name == "IrisShader");
    }

    [Fact]
    public void Wearing_eyes_never_switches_off_the_shader_framework_they_need()
    {
        ModRow Row(string id, bool on) => new(new ModId(id), id, on, 0, false, true);
        var rows = new[] { Row("BlindEye", false), Row("AuroraIris", true), Row("OtherEyes", true) };
        var paths = new Dictionary<ModId, HashSet<string>>
        {
            [new ModId("BlindEye")] = [IrisMaterial],
            [new ModId("AuroraIris")] = [IrisMaterial, IrisShader], // a shader framework that ships sample eyes
            [new ModId("OtherEyes")] = [IrisMaterial],
        };
        var outfit = new Outfit(1, "Everyday", [new OutfitMod(new ModId("BlindEye"), "BlindEye", new Dictionary<string, IReadOnlyList<string>>())],
            OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now,
            Snapshot: new OutfitSnapshot(CaptureMode.CompleteOutfit, LookParts.EnabledMods, null, [], "Self", AppearanceCategory.CompleteAppearance));

        var plan = OutfitPlanner.Plan(outfit, Coll, rows, new Dictionary<ModId, ModSettings>(), _ => ["appearance"], paths);

        Assert.Equal(["OtherEyes"], plan.Changes.Where(c => c.Kind == ChangeKind.Disable).Select(c => c.Name));
        Assert.Contains(plan.Warnings ?? [], w => w.Contains("AuroraIris", StringComparison.Ordinal));
    }

    [Fact]
    public void An_eye_mod_the_outfit_already_outranks_stays_on_but_a_rival_that_would_show_is_switched_off()
    {
        ModRow Row(string id, bool on, int priority) => new(new ModId(id), id, on, priority, false, true);
        var rows = new[] { Row("BlindEye", true, 10), Row("CustomEyes", true, 1), Row("RivalEyes", true, 20) };
        var paths = new Dictionary<ModId, HashSet<string>>
        {
            [new ModId("BlindEye")] = [IrisMaterial],
            [new ModId("CustomEyes")] = [IrisMaterial],
            [new ModId("RivalEyes")] = [IrisMaterial],
        };
        var outfit = new Outfit(1, "Everyday", [new OutfitMod(new ModId("BlindEye"), "BlindEye", new Dictionary<string, IReadOnlyList<string>>())],
            OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now,
            Snapshot: new OutfitSnapshot(CaptureMode.CompleteOutfit, LookParts.EnabledMods, null, [], "Self", AppearanceCategory.CompleteAppearance));

        var plan = OutfitPlanner.Plan(outfit, Coll, rows, new Dictionary<ModId, ModSettings>(), _ => ["appearance"], paths);

        Assert.Equal(["RivalEyes"], plan.Changes.Where(c => c.Kind == ChangeKind.Disable).Select(c => c.Name));
        Assert.Contains(plan.Warnings ?? [], w => w.Contains("CustomEyes", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_the_character_list_detection_says_so()
    {
        var (engine, lib) = await Rig("Hair");
        engine.Loaded = null;
        var d = await new AppearanceDetector(engine, lib, null).DetectAsync(ct: Ct);
        Assert.False(d.FromCharacter);
        Assert.NotNull(d.Problem);
    }

    // ───────────── planner ─────────────

    private static readonly CollectionInfo Coll = new(new CollectionId(Guid.NewGuid()), "Self");

    [Fact]
    public void Complete_snapshot_switches_off_the_competing_hair_but_keeps_other_hair_mods_and_foundations()
    {
        ModRow Row(string id, bool on) => new(new ModId(id), id, on, 0, false, true);
        var rows = new[] { Row("OutfitHair", false), Row("OutfitTop", true), Row("RivalHair", true), Row("SpareHair", true), Row("Framework", true), Row("Dance", true) };
        var paths = new Dictionary<ModId, HashSet<string>>
        {
            [new ModId("OutfitHair")] = [HairFile],
            [new ModId("OutfitTop")] = [TopFile, BodyFile],
            [new ModId("RivalHair")] = [HairFile],
            [new ModId("SpareHair")] = [OtherHairFile],
            [new ModId("Framework")] = [BodyFile],
            [new ModId("Dance")] = ["chara/action/emote/dance.tmb"],
        };
        var outfit = new Outfit(1, "Look",
            [new OutfitMod(new ModId("OutfitHair"), "OutfitHair", new Dictionary<string, IReadOnlyList<string>>()),
             new OutfitMod(new ModId("OutfitTop"), "OutfitTop", new Dictionary<string, IReadOnlyList<string>>())],
            OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now,
            Snapshot: new OutfitSnapshot(CaptureMode.CompleteOutfit, LookParts.EnabledMods, null, [], "Self", AppearanceCategory.CompleteAppearance));

        var plan = OutfitPlanner.Plan(outfit, Coll, rows, new Dictionary<ModId, ModSettings>(), _ => ["appearance"], paths);

        var off = plan.Changes.Where(c => c.Kind == ChangeKind.Disable).Select(c => c.Name).ToList();
        Assert.Equal(["RivalHair"], off);
        Assert.Contains(plan.Changes, c => c.Name == "OutfitHair" && c.Kind == ChangeKind.Enable);
        Assert.Contains(plan.Warnings ?? [], w => w.Contains("Framework", StringComparison.Ordinal));
    }

    [Fact]
    public void Legacy_snapshot_never_touches_hair()
    {
        ModRow Row(string id, bool on) => new(new ModId(id), id, on, 0, false, true);
        var rows = new[] { Row("OutfitTop", false), Row("RivalHair", true) };
        var paths = new Dictionary<ModId, HashSet<string>> { [new ModId("OutfitTop")] = [TopFile], [new ModId("RivalHair")] = [HairFile] };
        var outfit = new Outfit(1, "Old", [new OutfitMod(new ModId("OutfitTop"), "OutfitTop", new Dictionary<string, IReadOnlyList<string>>())],
            OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now,
            Snapshot: new OutfitSnapshot(CaptureMode.CompleteOutfit, LookParts.EnabledMods, null, [], "Self"));

        var plan = OutfitPlanner.Plan(outfit, Coll, rows, new Dictionary<ModId, ModSettings>(),
            id => id == new ModId("RivalHair") ? ["appearance/hair"] : ["clothing"], paths);

        Assert.DoesNotContain(plan.Changes, c => c.Name == "RivalHair");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Idle_mods_pair_with_an_outfit_when_animations_are_captured(bool animationsCaptured)
    {
        const string idle = "chara/human/c1801/animation/a0001/bt_common/resident/idle.pap";
        Assert.Equal(AppearanceCategory.Animations, AppearanceClassifier.Classify(idle));
        ModRow Row(string id, bool on) => new(new ModId(id), id, on, 0, false, true);
        var rows = new[] { Row("OutfitTop", true), Row("OutfitIdle", false), Row("RivalIdle", true) };
        var paths = new Dictionary<ModId, HashSet<string>>
        {
            [new ModId("OutfitTop")] = [TopFile], [new ModId("OutfitIdle")] = [idle], [new ModId("RivalIdle")] = [idle],
        };
        var parts = AppearanceCategory.CompleteAppearance | (animationsCaptured ? AppearanceCategory.Animations : AppearanceCategory.None);
        var outfit = new Outfit(1, "Look",
            [new OutfitMod(new ModId("OutfitTop"), "OutfitTop", new Dictionary<string, IReadOnlyList<string>>()),
             new OutfitMod(new ModId("OutfitIdle"), "OutfitIdle", new Dictionary<string, IReadOnlyList<string>>())],
            OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now,
            Snapshot: new OutfitSnapshot(CaptureMode.CompleteOutfit, LookParts.EnabledMods, null, [], "Self", parts));

        var plan = OutfitPlanner.Plan(outfit, Coll, rows, new Dictionary<ModId, ModSettings>(), _ => ["animations/idles"], paths);

        Assert.Contains(plan.Changes, c => c.Name == "OutfitIdle" && c.Kind == ChangeKind.Enable);
        Assert.Equal(animationsCaptured, plan.Changes.Any(c => c.Name == "RivalIdle" && c.Kind == ChangeKind.Disable));
    }

    // ───────────── Customize+ / Simple Heels ─────────────

    private sealed class FakeBody : IBodyScaleBridge
    {
        public List<string> Applied { get; } = [];
        public int Clears;
        public string? Current;
        public BodyScaleSnapshot? Capture { get; set; }
        public int Session { get; set; }
        public IntegrationInfo Info => new("Customize+", IsAvailable, "ok", "6.4", [], [], [], null);
        public bool IsAvailable { get; set; } = true;
        public event Action? Changed { add { } remove { } }
        public Task RefreshAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<(BridgeResult Result, BodyScaleSnapshot? Snapshot)> CaptureAsync(CancellationToken ct = default) => Task.FromResult((BridgeResult.Success, Capture));

        public Task<BridgeResult> ApplyAsync(string bonesJson, CancellationToken ct = default)
        {
            Assert.Null(Current); // never stacked: the previous temporary profile is removed first
            Applied.Add(bonesJson);
            Current = bonesJson;
            return Task.FromResult(BridgeResult.Success);
        }

        public Task<BridgeResult> ClearAsync(CancellationToken ct = default) => Task.FromResult(ClearNow());

        public BridgeResult ClearNow()
        {
            Clears++;
            Current = null;
            return BridgeResult.Success;
        }

        // The user's profiles: profile id → its templates (id, name, ticked).
        public Dictionary<Guid, List<BodyScaleTemplate>> Profiles { get; } = [];
        public Guid? Active { get; set; }

        public Task<(BridgeResult Result, IReadOnlyList<BodyScaleTemplate>? Templates)> GetTemplatesAsync(Guid profile, CancellationToken ct = default)
            => Task.FromResult(Profiles.TryGetValue(profile, out var t)
                ? (BridgeResult.Success, (IReadOnlyList<BodyScaleTemplate>?)t.ToList())
                : (BridgeResult.Fail("The saved Customize+ profile no longer exists."), null));

        public Task<BridgeResult> SetTemplateEnabledAsync(Guid profile, Guid template, bool enabled, CancellationToken ct = default)
        {
            if (!Profiles.TryGetValue(profile, out var list) || list.FindIndex(t => t.Id == template) is var i && i < 0)
                return Task.FromResult(BridgeResult.Fail("gone"));
            list[i] = list[i] with { Enabled = enabled };
            return Task.FromResult(BridgeResult.Success);
        }

        public Task<Guid?> GetActiveProfileIdAsync(CancellationToken ct = default) => Task.FromResult(Active);

        public Task<SavedProfileStatus> CompareAsync(BodyScaleSnapshot saved, CancellationToken ct = default) => Task.FromResult(SavedProfileStatus.Same);
        public void Open() { }
    }

    private sealed class FakeHeels : IHeelsBridge
    {
        public string? Current;
        public HeelsSnapshot? Capture { get; set; }
        public int Session { get; set; }
        public IntegrationInfo Info => new("Simple Heels", IsAvailable, "ok", "2.5", [], [], [], null);
        public bool IsAvailable { get; set; } = true;
        public event Action? Changed { add { } remove { } }
        public Task RefreshAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<(BridgeResult Result, HeelsSnapshot? Snapshot)> CaptureAsync(CancellationToken ct = default) => Task.FromResult((BridgeResult.Success, Capture));

        public Task<BridgeResult> ApplyAsync(string json, CancellationToken ct = default)
        {
            Current = json;
            return Task.FromResult(BridgeResult.Success);
        }

        public Task<BridgeResult> ClearAsync(CancellationToken ct = default) => Task.FromResult(ClearNow());

        public BridgeResult ClearNow()
        {
            if (!IsAvailable)
                return BridgeResult.Fail("Simple Heels is not loaded.");
            Current = null;
            return BridgeResult.Success;
        }

        public void Open() { }
    }

    [Fact]
    public async Task An_offset_applied_before_simple_heels_restarted_is_forgotten()
    {
        var heels = new FakeHeels();
        using var ext = new ExternalAppearanceService(null, heels);
        static OutfitSnapshot? Snap(Outfit o) => o.Snapshot;
        var a = WithExternal("A", null, ExternalAppearanceService.HeelsFromJson("""{"DefaultOffset":0.05}""", DateTimeOffset.Now));
        var b = WithExternal("B", null, ExternalAppearanceService.HeelsFromJson("""{"DefaultOffset":0.1}""", DateTimeOffset.Now));
        await ext.ApplyAsync(a, [], Ct);
        Assert.Contains("0.05", ext.AppliedHeels);

        (heels.Current, heels.Session) = (null, 1);
        heels.Capture = ExternalAppearanceService.HeelsFromJson("""{"DefaultOffset":0.2}""", DateTimeOffset.Now);
        Assert.Null(ext.AppliedHeels);
        Assert.Equal(0.2f, (await ext.CaptureAsync(false, true, Ct)).Heels!.Offset); // what the character shows, not A's

        var before = ext.Remember(Snap(b));
        await ext.ApplyAsync(b, [], Ct);
        Assert.Contains("0.1", heels.Current);
        await ext.RestoreAsync(before, [], Ct);
        Assert.Null(heels.Current); // not A's offset
    }

    [Fact]
    public async Task Body_scaling_set_before_customize_plus_restarted_is_forgotten()
    {
        var body = new FakeBody();
        using var ext = new ExternalAppearanceService(body, null);
        var mine = ExternalAppearanceService.BodyFromJson(ExternalAppearanceService.NoBones, null, DateTimeOffset.Now);
        await ext.ApplyAsync(WithExternal("A", mine, null), [], Ct);
        Assert.NotNull(ext.AppliedBody);

        (body.Current, body.Session) = (null, 1);
        body.Capture = ExternalAppearanceService.BodyFromJson(Bones, "Own", DateTimeOffset.Now);
        Assert.Equal(Bones, (await ext.CaptureAsync(true, false, Ct)).BodyScale!.BonesJson); // what the character shows, not A's

        var b = WithExternal("B", mine, null);
        var before = ext.Remember(b.Snapshot);
        await ext.ApplyAsync(b, [], Ct);
        await ext.RestoreAsync(before, [], Ct);
        Assert.Null(body.Current); // not A's scaling
    }

    [Fact]
    public async Task Body_scaling_and_heels_are_in_place_only_as_the_outfit_saved_them()
    {
        var (profile, slim, tall) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var body = new FakeBody { Active = profile };
        body.Profiles[profile] = [new(slim, "Slim", false, 1), new(tall, "Tall", true, 1)];
        var heels = new FakeHeels();
        using var ext = new ExternalAppearanceService(body, heels);
        var saved = ExternalAppearanceService.BodyFromJson(Bones, "P", DateTimeOffset.Now) with
        {
            ProfileId = profile, Templates = [new(slim, "Slim", true, 1), new(tall, "Tall", false, 1)],
        };
        var outfit = WithExternal("A", saved, ExternalAppearanceService.HeelsFromJson("""{"DefaultOffset":0.05}""", DateTimeOffset.Now));
        Assert.False(await ext.InPlaceAsync(outfit.Snapshot!, Ct));
        await ext.ApplyAsync(outfit, [], Ct);
        Assert.True(await ext.InPlaceAsync(outfit.Snapshot!, Ct));

        body.Profiles[profile][0] = new(slim, "Slim", false, 1);
        Assert.False(await ext.InPlaceAsync(outfit.Snapshot!, Ct));
        body.Profiles[profile][0] = new(slim, "Slim", true, 1);
        heels.Session = 1; // Simple Heels was restarted
        Assert.False(await ext.InPlaceAsync(outfit.Snapshot!, Ct));
        heels.IsAvailable = false; // nothing that wearing it again could do
        Assert.True(await ext.InPlaceAsync(outfit.Snapshot!, Ct));
        Assert.True(await ext.InPlaceAsync(WithExternal("Plain", null, null).Snapshot!, Ct));
    }

    [Fact]
    public async Task Undo_says_nothing_about_heels_that_were_never_applied()
    {
        using var ext = new ExternalAppearanceService(null, new FakeHeels { IsAvailable = false });
        var outfit = WithExternal("Tall", null, ExternalAppearanceService.HeelsFromJson("""{"DefaultOffset":0.05}""", DateTimeOffset.Now));
        var before = ext.Remember(outfit.Snapshot);
        await ext.ApplyAsync(outfit, [], Ct);
        var problems = new List<string>();
        await ext.RestoreAsync(before, problems, Ct);
        Assert.Empty(problems);
    }

    private static Outfit WithExternal(string name, BodyScaleSnapshot? body, HeelsSnapshot? heels)
        => new(1, name, [], OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now,
            Snapshot: new OutfitSnapshot(CaptureMode.CompleteOutfit,
                (body is null ? LookParts.None : LookParts.BodyScale) | (heels is null ? LookParts.None : LookParts.Heels), null, [], "Self",
                AppearanceCategory.CompleteAppearance, body, heels));

    private const string Bones = """{"Bones":{"j_kosi":{"Scaling":{"X":1.1}}}}""";

    [Fact]
    public async Task Body_scaling_and_heels_apply_replace_and_undo_without_stacking()
    {
        var body = new FakeBody();
        var heels = new FakeHeels();
        using var ext = new ExternalAppearanceService(body, heels);
        var problems = new List<string>();

        var tall = WithExternal("Tall", ExternalAppearanceService.BodyFromJson(Bones, "Tall", DateTimeOffset.Now),
            ExternalAppearanceService.HeelsFromJson("""{"DefaultOffset":0.05}""", DateTimeOffset.Now));
        var before = ext.Remember(tall.Snapshot);
        await ext.ApplyAsync(tall, problems, Ct);
        Assert.Equal(Bones, body.Current);
        Assert.Contains("0.05", heels.Current);

        // A second outfit replaces the first; its saved zero offset is applied as "no offset", not skipped.
        var flat = WithExternal("Flat", ExternalAppearanceService.BodyFromJson(ExternalAppearanceService.NoBones, null, DateTimeOffset.Now),
            ExternalAppearanceService.HeelsFromJson("{}", DateTimeOffset.Now));
        // Captured "nothing" is still captured: it is restored, unlike an outfit that did not save heels at all.
        Assert.Equal((0f, ExternalCapture.Nothing, true), (flat.Snapshot!.Heels!.Offset, flat.Snapshot.Heels.State, flat.Snapshot.RestoresHeels));
        await ext.ApplyAsync(flat, problems, Ct);
        Assert.Equal(ExternalAppearanceService.NoBones, body.Current);
        Assert.Equal("{}", heels.Current);

        // An outfit that saved neither leaves both as they are.
        await ext.ApplyAsync(WithExternal("Plain", null, null), problems, Ct);
        Assert.Equal(ExternalAppearanceService.NoBones, body.Current);

        // Undo of the first apply: nothing was applied before, so Wardrobe's overrides are removed.
        await ext.RestoreAsync(before, problems, Ct);
        Assert.Null(body.Current);
        Assert.Null(heels.Current);
        Assert.Empty(problems);
    }

    private static BodyScaleSnapshot SavedProfile(Guid profile, params BodyScaleTemplate[] templates)
        => new(ExternalCapture.Complete, profile, "test", templates, Bones, 1, ExternalAppearanceService.Hash(Bones), null, DateTimeOffset.Now);

    [Fact]
    public async Task Saved_templates_are_ticked_in_the_users_profile_and_undo_puts_the_old_ticks_back()
    {
        Guid profile = Guid.NewGuid(), zoey = Guid.NewGuid(), test = Guid.NewGuid();
        var body = new FakeBody { Active = profile };
        body.Profiles[profile] = [new(zoey, "Zoey", false, 10), new(test, "test", true, 10)];
        using var ext = new ExternalAppearanceService(body, null);
        var problems = new List<string>();

        // Saved with "Zoey" ticked and "test" unticked.
        var outfit = WithExternal("Zoey", SavedProfile(profile, new BodyScaleTemplate(zoey, "Zoey", true, 10), new(test, "test", false, 10)), null);
        var before = ext.Remember(outfit.Snapshot);
        var switched = await ext.ApplyAsync(outfit, problems, Ct);

        Assert.Empty(problems);
        Assert.Empty(body.Applied); // no temporary profile: the user's profile stays editable
        Assert.Null(ext.AppliedBody);
        Assert.Equal([true, false], body.Profiles[profile].Select(t => t.Enabled));
        Assert.Equal(2, switched.Count);

        await ext.RestoreAsync(before with { Templates = switched }, problems, Ct);
        Assert.Equal([false, true], body.Profiles[profile].Select(t => t.Enabled));
        Assert.Empty(problems);
        Assert.Equal(0, body.Clears); // never removes a temporary profile Wardrobe did not set
    }

    [Fact]
    public async Task What_an_outfit_applied_belongs_to_the_character_wearing_it()
    {
        var body = new FakeBody { Active = Guid.NewGuid() };
        var who = new FixedCharacter(new Wardrobe.Contracts.Profiles.CurrentCharacter(1, "a", null));
        using var ext = new ExternalAppearanceService(body, null, who);
        await ext.ApplyAsync(WithExternal("Old", ExternalAppearanceService.BodyFromJson(Bones, null, DateTimeOffset.Now), null), [], Ct);
        Assert.NotNull(ext.AppliedBody);

        who.Who = new(2, "b", null);
        await ext.FollowCharacterAsync(Ct);
        Assert.Null(ext.AppliedBody);
        who.Who = null; // logging out changes nothing
        await ext.FollowCharacterAsync(Ct);
        who.Who = new(1, "a", null);
        await ext.FollowCharacterAsync(Ct);
        Assert.NotNull(ext.AppliedBody);

        who.Who = new(2, "b", null);
        await ext.FollowCharacterAsync(Ct);
        body.Session++; // removed at the login
        who.Who = new(1, "a", null);
        await ext.FollowCharacterAsync(Ct);
        Assert.Null(ext.AppliedBody);
    }

    [Fact]
    public async Task A_deleted_profile_or_template_falls_back_to_the_saved_copy_and_says_so()
    {
        Guid profile = Guid.NewGuid(), zoey = Guid.NewGuid();
        var body = new FakeBody { Active = profile };
        using var ext = new ExternalAppearanceService(body, null);
        var problems = new List<string>();

        await ext.ApplyAsync(WithExternal("Gone", SavedProfile(profile, new BodyScaleTemplate(zoey, "Zoey", true, 10)), null), problems, Ct);
        Assert.Equal(Bones, body.Current);
        Assert.Single(problems);

        // The profile is back but the ticked template was deleted: still the fallback.
        body.Profiles[profile] = [new(Guid.NewGuid(), "Other", true, 3)];
        problems.Clear();
        await ext.ApplyAsync(WithExternal("Gone", SavedProfile(profile, new BodyScaleTemplate(zoey, "Zoey", true, 10)), null), problems, Ct);
        Assert.Contains(problems, p => p.Contains("\"Zoey\""));
        Assert.Equal(Bones, body.Current);
    }

    [Fact]
    public async Task Switching_templates_removes_wardrobes_temporary_profile_and_warns_when_the_profile_is_not_active()
    {
        Guid profile = Guid.NewGuid(), zoey = Guid.NewGuid();
        var body = new FakeBody { Active = Guid.NewGuid() };
        body.Profiles[profile] = [new(zoey, "Zoey", false, 10)];
        using var ext = new ExternalAppearanceService(body, null);
        var problems = new List<string>();

        await ext.ApplyAsync(WithExternal("Old", ExternalAppearanceService.BodyFromJson(Bones, null, DateTimeOffset.Now), null), problems, Ct);
        Assert.NotNull(ext.AppliedBody);

        await ext.ApplyAsync(WithExternal("Zoey", SavedProfile(profile, new BodyScaleTemplate(zoey, "Zoey", true, 10)), null), problems, Ct);
        Assert.Null(body.Current);
        Assert.Null(ext.AppliedBody);
        Assert.True(body.Profiles[profile][0].Enabled);
        Assert.Contains(problems, p => p.Contains("not the profile applied"));
    }

    [Fact]
    public void Merged_undo_keeps_the_earliest_template_state()
    {
        Guid p = Guid.NewGuid(), a = Guid.NewGuid(), b = Guid.NewGuid();
        var c = new CollectionInfo(new CollectionId(Guid.NewGuid()), "Self");
        var first = new UndoRecord("a", c, [], null, DateTimeOffset.Now, External: new ExternalBefore(true, null, false, null, [new(p, a, "A", false)]));
        var second = new UndoRecord("b", c, [], null, DateTimeOffset.Now,
            External: new ExternalBefore(true, null, false, null, [new(p, a, "A", true), new(p, b, "B", true)]));
        var merged = UndoRecords.Merge(first, second).External!.Templates!;
        Assert.Equal([(a, false), (b, true)], merged.Select(t => (t.TemplateId, t.Enabled)));
    }

    [Fact]
    public async Task Unavailable_plugins_are_reported_not_thrown_and_capture_lists_the_gap()
    {
        var body = new FakeBody { IsAvailable = false };
        using var ext = new ExternalAppearanceService(body, null);
        var problems = new List<string>();
        await ext.ApplyAsync(WithExternal("Tall", ExternalAppearanceService.BodyFromJson(Bones, "Tall", DateTimeOffset.Now), null), problems, Ct);
        Assert.Single(problems);
        Assert.Empty(body.Applied);

        var c = await ext.CaptureAsync(true, true, Ct);
        Assert.Null(c.BodyScale);
        Assert.Null(c.Heels);
        Assert.Equal(2, c.Gaps.Count);
    }

    [Fact]
    public async Task Unloading_removes_wardrobes_overrides()
    {
        var body = new FakeBody();
        var ext = new ExternalAppearanceService(body, null);
        await ext.ApplyAsync(WithExternal("Tall", ExternalAppearanceService.BodyFromJson(Bones, "Tall", DateTimeOffset.Now), null), [], Ct);
        ext.Dispose();
        Assert.Null(body.Current);
    }

    [Fact]
    public void Merged_undo_keeps_the_earliest_external_state_per_plugin()
    {
        var c = new CollectionInfo(new CollectionId(Guid.NewGuid()), "Self");
        var first = new UndoRecord("a", c, [], null, DateTimeOffset.Now, External: new ExternalBefore(true, null, false, null));
        var second = new UndoRecord("b", c, [], null, DateTimeOffset.Now, External: new ExternalBefore(true, Bones, true, "{}"));
        var merged = UndoRecords.Merge(first, second).External!;
        Assert.Equal((true, (string?)null, true, (string?)"{}"), (merged.BodyTouched, merged.Body, merged.HeelsTouched, merged.Heels));
    }

    [Fact]
    public void Json_helpers_read_bones_and_heels()
    {
        Assert.Equal(1, ExternalAppearanceService.BoneCount(Bones));
        Assert.Equal(0, ExternalAppearanceService.BoneCount("not json"));
        Assert.Equal(ExternalCapture.Nothing, ExternalAppearanceService.BodyFromJson(ExternalAppearanceService.NoBones, null, DateTimeOffset.Now).State);
        var h = ExternalAppearanceService.HeelsFromJson("""{"DefaultOffset":0.1,"TempOffset":{"X":0},"EmoteConfigs":[{},{}]}""", DateTimeOffset.Now);
        Assert.Equal((0.1f, true, 2), (h.Offset, h.HasTemporaryOffset, h.EmoteOffsets));
        Assert.Equal(ExternalAppearanceService.Hash(Bones), ExternalAppearanceService.Hash(Bones));
    }

    // ───────────── Glamourer customization merge ─────────────

    [Fact]
    public void Recapturing_hair_takes_only_the_hair_values()
    {
        const string saved = """{"Equipment":{"Body":{"ItemId":5}},"Customize":{"Hairstyle":{"Value":1},"Face":{"Value":2}},"Parameters":{"HairDiffuse":{"Red":0.1}}}""";
        const string now = """{"Equipment":{"Body":{"ItemId":9}},"Customize":{"Hairstyle":{"Value":7},"Face":{"Value":8}},"Parameters":{"HairDiffuse":{"Red":0.9}}}""";
        var j = Assert.IsType<JsonObject>(JsonNode.Parse(LookFilter.MergeCustomize(saved, now, AppearanceCategory.Hair)));
        Assert.Equal(7, (int)j["Customize"]!["Hairstyle"]!["Value"]!);
        Assert.Equal(2, (int)j["Customize"]!["Face"]!["Value"]!);
        Assert.Equal(0.9, (double)j["Parameters"]!["HairDiffuse"]!["Red"]!, 3);
        Assert.Equal(5, (int)j["Equipment"]!["Body"]!["ItemId"]!);
    }

    // ───────────── Open in Penumbra ─────────────

    private sealed class FakeUi(EngineResult result) : IEngineUi
    {
        public List<(ModId, string?)> Opened { get; } = [];

        public Task<EngineResult> OpenModAsync(ModId mod, string? name, CancellationToken ct = default)
        {
            Opened.Add((mod, name));
            return Task.FromResult(result);
        }
    }

    [Fact]
    public async Task Navigation_is_unavailable_without_a_window_and_reports_fallbacks()
    {
        var (engine, lib) = await Rig();
        var nav = new ModNavigationService(engine, lib);
        Assert.False(nav.IsAvailable);
        Assert.False(await nav.OpenAsync(new ModId("Hair"), "Hair", Ct));
        Assert.True(nav.LastFailed);

        var ui = new FakeUi(EngineResult.Fail(EngineStatus.NotFound, "Not found."));
        engine.UiFacet = ui;
        engine.Caps = new EngineCapabilitySetBuilder().Supported(EngineCapability.EnumerateMods).Supported(EngineCapability.OpenModInUi).Build();
        Assert.True(nav.IsAvailable);
        Assert.False(await nav.OpenAsync(new ModId("Hair"), "Old name", Ct));
        Assert.Equal((new ModId("Hair"), (string?)"Hair"), ui.Opened.Single()); // the current library name wins over the saved one
        Assert.Contains("mod list", nav.LastMessage, StringComparison.Ordinal);
    }

    // ───────────── collection assignment watch ─────────────

    [Fact]
    public async Task A_changed_collection_assignment_is_noticed()
    {
        var (engine, lib) = await Rig("Hair");
        using var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, new RecordingStore()), TimeSpan.FromMilliseconds(1));
        await sync.FullSyncAsync(Ct);
        Assert.False(await sync.CheckCollectionAsync(Ct));
        engine.LocalCollection = new CollectionInfo(new CollectionId(Guid.NewGuid()), "Other");
        Assert.True(await sync.CheckCollectionAsync(Ct));
    }
}
