using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;

namespace Wardrobe.UI;

/// <summary>
/// Complete appearance capture in the save/edit dialog: which parts of the look are captured (presets and per-part checkboxes), the mods
/// found behind each part (from what the character has loaded) with how each was found, per-part recapture, per-mod "update from
/// current", Customize+ and Simple Heels, and the upgrade of outfits saved before this existed. Nothing in the game changes here.
/// </summary>
public sealed partial class SaveOutfitWindow
{
    private static readonly (string Name, AppearanceCategory Value, string Help)[] Presets =
    [
        ("Complete Appearance", AppearanceCategory.CompleteAppearance,
            "Clothing, accessories, weapons, hair, body, face, skin, eyes, racial features, nails/teeth, dyes, mod settings and required dependencies."),
        ("Appearance Only", AppearanceCategory.AppearanceOnly, "Hair, body, face, skin, eyes and racial features — no clothing mods."),
        ("Clothing Only", AppearanceCategory.ClothingOnly, "Clothing, accessories, weapons and their dyes — like outfits saved before complete appearance capture."),
        ("Select All", AppearanceCategory.All, "Everything, including animations, poses, audio and effects."),
    ];

    // Results of background reads, applied on the next frame (the dialog's state is only changed while drawing).
    private readonly ConcurrentQueue<Action> pending = new();

    private AppearanceCategory capture = AppearanceCategory.CompleteAppearance;
    private bool legacy;
    private AppearanceDetection? detection;
    private AppearanceCategory fresh; // the parts taken from the character now; the others are as saved
    private Dictionary<ModId, ModAppearance> appearance = [];
    private HashSet<ModId> refresh = [];
    private bool includeBody;
    private bool includeHeels;
    private BodyScaleSnapshot? bodyScale;
    private HeelsSnapshot? heels;
    private List<string> gaps = [];
    private SavedProfileStatus bodyStatus = SavedProfileStatus.Unknown;
    private string? recapturing;
    private bool readingBody;
    private bool readingHeels;
    private string? bodyKept; // why the saved body scaling (or heels) stayed when it was read again; not saved with the outfit
    private string? heelsKept;
    private bool checkingExternal;

    /// <summary>The dialog uses complete appearance capture (the outfit is not a legacy clothing-only one, and the mode picks mods).</summary>
    private bool UsesAppearance => mode == CaptureMode.CompleteOutfit && outfits.Detector is not null && !legacy;

    private void RunPending()
    {
        while (pending.TryDequeue(out var a))
            a();
    }

    /// <summary>Appearance state for a new outfit, or from the outfit being edited.</summary>
    private void ResetAppearance(Outfit? existing)
    {
        recapturing = bodyKept = heelsKept = null;
        refresh = [];
        bodyStatus = SavedProfileStatus.Unknown;
        detection = null;
        modeBefore = null;
        fresh = AppearanceCategory.None;
        var s = existing?.Snapshot;
        if (existing is null)
        {
            capture = AppearanceCategory.CompleteAppearance;
            legacy = false;
            appearance = [];
            bodyScale = null;
            heels = null;
            gaps = [];
            DefaultExternal();
            return;
        }

        legacy = s is null || (s.Mode == CaptureMode.CompleteOutfit && s.IsLegacy);
        capture = s?.Categories ?? AppearanceCategory.ClothingOnly;
        appearance = existing.Mods.Where(m => m.Appearance is not null).ToDictionary(m => m.Mod, m => m.Appearance!);
        bodyScale = s?.BodyScale;
        heels = s?.Heels;
        includeBody = s?.RestoresBodyScale ?? false;
        includeHeels = s?.RestoresHeels ?? false;
        gaps = s?.Gaps?.ToList() ?? [];
        var s1 = session;
        if (bodyScale is { ProfileId: not null } saved && outfits.External?.Body is { } bridge)
            bridge.CompareAsync(saved).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully)
                    Post(s1, () => bodyStatus = t.Result);
            }, TaskScheduler.Default);
    }

    /// <summary>Customize+ and Simple Heels are captured by default when they are there, except for a Glamourer-only look.</summary>
    private void DefaultExternal()
    {
        var on = mode != CaptureMode.AppearanceOnly;
        includeBody = on && outfits.External?.BodyAvailable == true;
        includeHeels = on && outfits.External?.HeelsAvailable == true;
    }

    /// <summary>
    /// Looks again for Customize+ and Simple Heels, which may have started after Wardrobe. With <paramref name="include"/>, one that was
    /// missing and is there now is captured like the other.
    /// </summary>
    private void RecheckExternal(bool include)
    {
        if (outfits.External is not { } ext || ext is { BodyAvailable: true, HeelsAvailable: true })
            return;
        var (hadBody, hadHeels, s) = (ext.BodyAvailable, ext.HeelsAvailable, session);
        checkingExternal = true;
        ext.RefreshAsync().ContinueWith(t => Post(s, () =>
        {
            checkingExternal = false;
            if (!include || legacy || mode == CaptureMode.AppearanceOnly)
                return;
            if (!hadBody && ext.BodyAvailable && !includeBody)
            {
                includeBody = true;
                CaptureBody();
            }

            if (!hadHeels && ext.HeelsAvailable && !includeHeels)
            {
                includeHeels = true;
                CaptureHeels();
            }
        }), TaskScheduler.Default);
    }

    /// <summary>Takes the mods and detection of a fresh capture (the whole look).</summary>
    private void ApplyCapture(LookCapture c)
    {
        fromWorn = c.FromWornItems;
        detection = c.Detection;
        fresh = ~AppearanceCategory.None;
        refresh = [];
        // The parts ticked now (they may have changed while the capture ran).
        appearance = c.Detection is { } d ? d.For(capture).ToDictionary(x => x.Mod, x => x.ToAppearance()) : [];
        mods = c.Detection is not null ? appearance.Keys.ToHashSet() : c.Mods.Select(r => r.Id).ToHashSet();
    }

    private void CaptureExternal()
    {
        if (includeBody)
            CaptureBody();
        if (includeHeels)
            CaptureHeels();
    }

    private void CaptureBody()
    {
        if (outfits.External is not { } ext)
            return;
        readingBody = true;
        bodyKept = null;
        var s = session;
        ext.CaptureAsync(true, false).ContinueWith(t => Post(s, () =>
        {
            readingBody = false;
            var read = t.IsCompletedSuccessfully ? t.Result : new ExternalCaptureResult(null, null, [$"Body scaling not captured: {t.Exception?.GetBaseException().Message}"]);
            if (read.BodyScale is null && bodyScale is not null)
            {
                bodyKept = $"The body scaling of this outfit stayed as it was: {string.Join(" ", read.Gaps)}";
                return;
            }

            gaps.RemoveAll(g => g.Contains("Customize+", StringComparison.Ordinal) || g.StartsWith("Body scaling", StringComparison.Ordinal));
            bodyScale = read.BodyScale;
            bodyStatus = SavedProfileStatus.Same;
            gaps.AddRange(read.Gaps);
        }), TaskScheduler.Default);
    }

    private void CaptureHeels()
    {
        if (outfits.External is not { } ext)
            return;
        readingHeels = true;
        heelsKept = null;
        var s = session;
        ext.CaptureAsync(false, true).ContinueWith(t => Post(s, () =>
        {
            readingHeels = false;
            var read = t.IsCompletedSuccessfully ? t.Result : new ExternalCaptureResult(null, null, [$"Heels not captured: {t.Exception?.GetBaseException().Message}"]);
            if (read.Heels is null && heels is not null)
            {
                heelsKept = $"The heels of this outfit stayed as they were: {string.Join(" ", read.Gaps)}";
                return;
            }

            gaps.RemoveAll(g => g.Contains("Heels", StringComparison.Ordinal));
            heels = read.Heels;
            gaps.AddRange(read.Gaps);
        }), TaskScheduler.Default);
    }

    /// <summary>
    /// Changes the captured parts. Detected mods of newly ticked parts are added; mods whose every part is now unticked are dropped (mods
    /// added by hand, and mods saved before appearance capture, are never dropped this way). Dyes and mod settings follow their checkboxes.
    /// </summary>
    private void SetCapture(AppearanceCategory value)
    {
        var (added, changed) = (value & ~capture, value ^ capture);
        capture = value;
        foreach (var m in mods.ToList())
            if (appearance.TryGetValue(m, out var a) && a.Evidence != ModEvidence.Manual && (a.Categories & capture) == 0)
                mods.Remove(m);
        // A part ticked again gets its saved mods back, unless it was read from the character since or had none.
        foreach (var part in Enum.GetValues<AppearanceCategory>().Where(p => System.Numerics.BitOperations.IsPow2((uint)p) && (added & p) != 0))
        {
            var saved = (fresh & part) != 0 ? [] : (editing?.Mods ?? []).Where(m => m.Appearance is { } a && (a.Categories & part) != 0).ToList();
            foreach (var m in saved)
                if (mods.Add(m.Mod))
                    appearance[m.Mod] = m.Appearance!;
            if (saved.Count == 0)
                foreach (var x in detection?.For(part) ?? [])
                {
                    mods.Add(x.Mod);
                    appearance[x.Mod] = x.ToAppearance();
                }
        }

        PartsFollowCapture(changed); // the other boxes stay as the user ticked them
    }

    /// <summary>Ticks or unticks what belongs to these captured parts (dyes, mod settings) under "Include in saved look".</summary>
    private void PartsFollowCapture(AppearanceCategory changed)
    {
        if ((changed & AppearanceCategory.AdvancedDyes) != 0)
            parts = (capture & AppearanceCategory.AdvancedDyes) != 0 ? parts | LookParts.AdvancedDyes : parts & ~LookParts.AdvancedDyes;
        const LookParts settings = LookParts.ModOptions | LookParts.ModPriorities;
        if ((changed & AppearanceCategory.ModSettings) != 0)
            parts = (capture & AppearanceCategory.ModSettings) != 0 ? parts | settings : parts & ~settings;
    }

    /// <summary>
    /// Reads one part again from the character, keeping everything else: its detected mods are replaced (taking their current options and
    /// priority) and, for hair, face, eyes, skin, body and racial features, the matching Glamourer customization values are taken too.
    /// </summary>
    private void Recapture(AppearanceCategory part, string label, Action? failed = null)
    {
        recapturing = label;
        error = null;
        var s = session;
        outfits.CaptureLookAsync(CaptureMode.CompleteOutfit, part, false, false).ContinueWith(t => Post(s, () =>
        {
            recapturing = null;
            if (!t.IsCompletedSuccessfully)
            {
                error = t.Exception?.GetBaseException().Message ?? $"Reading {label} failed.";
                failed?.Invoke();
                return;
            }

            var c = t.Result;
            if (c.ModsProblem is { } unread)
            {
                error = $"Your mods could not be read, so {label} stays as it was: {unread}";
                failed?.Invoke();
                return;
            }

            detection = c.Detection ?? detection;
            fresh |= part;
            foreach (var m in mods.ToList())
                if (appearance.TryGetValue(m, out var a) && a.Evidence != ModEvidence.Manual
                                                         && (a.Categories & part) != 0 && (a.Categories & ~part & ~AppearanceCategory.Dependencies) == 0)
                    mods.Remove(m);
            foreach (var x in c.Detection?.For(part) ?? [])
            {
                mods.Add(x.Mod);
                appearance[x.Mod] = x.ToAppearance();
                refresh.Add(x.Mod);
            }

            if (state is { } saved && c.GlamourerState is { } now)
            {
                try
                {
                    state = LookFilter.MergeCustomize(saved, now, part);
                }
                catch (System.Text.Json.JsonException e)
                {
                    error = $"The Glamourer look could not be merged: {e.Message}";
                }
            }

            if ((part & AppearanceCategory.BodyScaling) != 0 && includeBody)
                CaptureBody();
        }), TaskScheduler.Default);
    }

    /// <summary>
    /// Turns an outfit saved before complete appearance capture into one: its saved mods stay (marked as clothing), and the hair, body, face…
    /// mods on the character now are added for review. Nothing is saved until Save Outfit.
    /// </summary>
    private void UpgradeSnapshot()
    {
        var before = (capture, includeBody, includeHeels);
        legacy = false;
        capture = AppearanceCategory.CompleteAppearance;
        foreach (var m in mods)
            if (!appearance.ContainsKey(m))
                appearance[m] = new ModAppearance(AppearanceCategory.Clothing, ModEvidence.Manual, 0, []);
        DefaultExternal();
        RecheckExternal(include: true); // before anything else looks for them, so it sees what was missing
        Recapture(AppearanceCategory.CompleteAppearance & ~AppearanceCategory.ClothingOnly | AppearanceCategory.Dependencies, "your appearance", () =>
        {
            legacy = true; // still the old outfit: the upgrade can be tried again
            (capture, includeBody, includeHeels) = before;
        });
        CaptureExternal();
    }

    /// <summary>Opens a legacy outfit and starts "Upgrade Appearance Snapshot" (the user reviews before saving).</summary>
    public void OpenUpgrade(Outfit existing)
    {
        Open(existing);
        if (legacy && outfits.Detector is not null)
            UpgradeSnapshot();
    }

    private void DrawLegacyBanner()
    {
        if (!legacy || mode != CaptureMode.CompleteOutfit || editing is null)
            return;
        ImGui.TextColored(Warn, "Legacy outfit: saved before complete appearance capture (clothing and accessories only).");
        ImGui.TextColored(Dim, "Wearing it never changes your hair, body or face mods. Upgrading reads them from your character now, for you to review.");
        if (outfits.Detector is not null && ImGui.Button("Upgrade Appearance Snapshot"))
            UpgradeSnapshot();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Keeps this outfit's mods and look, and adds the hair, body, face, skin… mods you have on now, plus body scaling and heels.\n"
                             + "Review the list before saving: untick anything that does not belong to this outfit.");
        ImGui.Spacing();
    }

    private void DrawAppearance(float scale)
    {
        if (ImGui.CollapsingHeader("Appearance capture###appcapture", ImGuiTreeNodeFlags.DefaultOpen))
            DrawCaptureChoices();
        DrawCapturedMods(scale);
    }

    private void DrawCaptureChoices()
    {
        var preset = Presets.FirstOrDefault(p => p.Value == capture).Name ?? "Custom";
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Preset");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(200 * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        if (ImGui.BeginCombo("##preset", preset))
        {
            foreach (var p in Presets)
            {
                if (ImGui.Selectable(p.Name, p.Value == capture))
                    SetCapture(p.Value);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(p.Help);
            }

            ImGui.Selectable("Custom", preset == "Custom", ImGuiSelectableFlags.Disabled);
            ImGui.EndCombo();
        }

        ImGui.SameLine();
        DrawDetectionStatus();

        if (ImGui.BeginTable("##capparts", 3, ImGuiTableFlags.SizingStretchSame))
        {
            foreach (var (cat, label) in AppearanceClassifier.Groups.Concat(AppearanceClassifier.Settings))
            {
                ImGui.TableNextColumn();
                var on = (capture & cat) != 0;
                if (ImGui.Checkbox($"{label}##cap{cat}", ref on))
                    SetCapture(on ? capture | cat : capture & ~cat);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(CaptureHelp(cat));
            }

            ImGui.EndTable();
        }
    }

    private void DrawDetectionStatus()
    {
        if (capturing || recapturing is not null)
        {
            ImGui.TextColored(Dim, recapturing is { } r ? $"reading {r}…" : "reading your character…");
            return;
        }

        if (detection is not { } d)
        {
            ImGui.TextColored(Dim, editing is null ? string.Empty : "Showing the saved mods. Recapture a part to read it from your character.");
            return;
        }

        if (d.FromCharacter)
            ImGui.TextColored(Good, $"Read from your character ({d.LoadedFiles} files loaded)");
        else
            ImGui.TextColored(Warn, "Inferred from enabled mods");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(d.FromCharacter
                ? "Penumbra listed the files your character has loaded; each mod that supplied one is marked \"on character\".\n"
                  + "Mods that may apply without showing there (file swaps, racial scaling) are marked \"inferred\".\n"
                  + (d.UnattributedFiles > 0 ? $"{d.UnattributedFiles} loaded files did not come from a mod folder (game files or temporary mods)." : "")
                : $"Your character's loaded files could not be read{(d.Problem is { } p ? $" ({p})" : "")}.\n"
                  + "Mods were picked from what enabled mods change; check the list before saving.");
    }

    private void DrawCapturedMods(float scale)
    {
        var shown = new HashSet<ModId>(mods);
        if (detection is { } d)
            shown.UnionWith(d.For(capture).Select(x => x.Mod));
        var rows = library.Snapshot.Mods.ToDictionary(r => r.Id);
        var found = detection?.Mods.ToDictionary(x => x.Mod) ?? [];

        if (!ImGui.CollapsingHeader($"Captured appearance ({mods.Count} mods)###capmods", ImGuiTreeNodeFlags.DefaultOpen))
            return;
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##modsearch", "Find another mod to add by hand", ref modSearch, 100);
        if (!ImGui.BeginChild("##capmodlist", new Vector2(0, 220 * scale), true))
        {
            ImGui.EndChild();
            return;
        }

        if (modSearch.Length > 0)
        {
            var search = modSearch;
            foreach (var r in library.Snapshot.Mods.Where(r => !shown.Contains(r.Id)
                                                                 && (r.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || categories.MatchesText(r.Id, search)))
                         .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Take(50))
            {
                var on = false;
                if (ImGui.Checkbox($"{r.Name}##add{r.Id.Directory}", ref on) && on)
                {
                    mods.Add(r.Id);
                    var guess = AppearanceClassifier.FromName(r.Name);
                    // Idle, pose and emote mods filed under Animations in the library go to "Animations & poses".
                    if (guess == AppearanceCategory.None && categories.PrimaryFor(r.Id).Any(c => c.CategoryKey == "animations" || c.CategoryKey.StartsWith("animations/", StringComparison.Ordinal)))
                        guess = AppearanceCategory.Animations;
                    appearance[r.Id] = found.TryGetValue(r.Id, out var x)
                        ? x.ToAppearance() with { Evidence = ModEvidence.Manual }
                        : new ModAppearance(guess == AppearanceCategory.None ? AppearanceCategory.Other : guess, ModEvidence.Manual, 0, []);
                    refresh.Add(r.Id);
                }
            }

            ImGui.Separator();
        }

        // Mods on the character that are not in the outfit are listed by what they change now.
        var byGroup = shown.GroupBy(m => appearance.TryGetValue(m, out var a) ? AppearanceClassifier.PrimaryGroup(a.Categories)
                : !mods.Contains(m) && found.TryGetValue(m, out var worn) ? AppearanceClassifier.PrimaryGroup(worn.Categories) : AppearanceCategory.None)
            .ToDictionary(g => g.Key, g => g.OrderBy(m => rows.GetValueOrDefault(m)?.Name ?? m.Directory, StringComparer.OrdinalIgnoreCase).ToList());
        foreach (var (group, label) in AppearanceClassifier.Groups.Prepend((AppearanceCategory.None, "Saved before appearance capture")))
        {
            if (!byGroup.TryGetValue(group, out var list))
            {
                if (group == AppearanceCategory.None || (capture & group) == 0 || outfits.Detector is null)
                    continue;
                list = [];
            }

            ImGui.TextUnformatted($"{label} ({list.Count(mods.Contains)})");
            if (group != AppearanceCategory.None && outfits.Detector is not null)
            {
                ImGui.SameLine();
                var reading = recapturing is not null || capturing; // read once: the click changes it
                if (reading)
                    ImGui.BeginDisabled();
                if (ImGui.SmallButton($"Recapture##rc{group}"))
                    Recapture(group, label.ToLowerInvariant());
                if (reading)
                    ImGui.EndDisabled();
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                    ImGui.SetTooltip($"Reads {label.ToLowerInvariant()} from your character again, with current options and priorities. Everything else stays as saved."
                                     + (group is AppearanceCategory.Clothing or AppearanceCategory.Accessories or AppearanceCategory.Weapons
                                         ? "\nThe gear in the Glamourer look is not changed; use \"Capture my current look\" for that."
                                         : "\nThe matching Glamourer customization values are taken too."));
            }

            if (list.Count == 0)
                ImGui.TextColored(Dim, "    nothing found");
            foreach (var m in list)
                DrawCapturedMod(m, rows.GetValueOrDefault(m)?.Name, found.GetValueOrDefault(m));
            ImGui.Spacing();
        }

        ImGui.EndChild();
        penumbra.DrawLastProblem();
    }

    private void DrawCapturedMod(ModId m, string? installedName, DetectedMod? found)
    {
        var saved = editing?.Mods.FirstOrDefault(x => x.Mod == m);
        var name = installedName ?? saved?.Name ?? m.Directory;
        ImGui.Indent();
        var on = mods.Contains(m);
        if (ImGui.Checkbox($"##inc{m.Directory}", ref on))
        {
            if (on)
            {
                mods.Add(m);
                if (found is not null)
                    appearance.TryAdd(m, found.ToAppearance());
            }
            else
            {
                mods.Remove(m);
            }
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(on ? "Included: wearing the outfit switches this mod on with its saved settings." : "Not included in this outfit.");
        ImGui.SameLine();
        if (installedName is null)
            ImGui.TextColored(Bad, $"{name} (not installed)");
        else
            ImGui.TextUnformatted(name);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(ModTooltip(appearance.GetValueOrDefault(m), found, saved));

        ImGui.SameLine();
        var (badge, colour) = appearance.GetValueOrDefault(m)?.Evidence switch
        {
            ModEvidence.Verified => ("on character", Good),
            ModEvidence.Inferred => ("inferred", Warn),
            ModEvidence.Manual => ("added by you", Dim),
            _ => ("saved earlier", Dim),
        };
        ImGui.TextColored(colour, badge);
        if (found?.Foundation == true)
        {
            ImGui.SameLine();
            ImGui.TextColored(Dim, "· shared framework");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Other looks rely on this mod too. Wearing other outfits never switches it off; you get a warning instead.");
        }

        ImGui.SameLine();
        penumbra.Button(m, name, small: true, id: $"sv{m.Directory}");
        if (saved is not null && installedName is not null && !modsRecaptured)
        {
            ImGui.SameLine();
            var updating = refresh.Contains(m);
            if (ImGui.SmallButton(updating ? $"Will update##up{m.Directory}" : $"Update from current##up{m.Directory}"))
            {
                if (updating)
                    refresh.Remove(m);
                else
                    refresh.Add(m);
            }

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(updating
                    ? "Saving takes this mod's options and priority as they are now. Click again to keep the saved ones."
                    : "Take this mod's current options and priority when saving (the other mods keep theirs).");
        }

        ImGui.Unindent();
    }

    private static string ModTooltip(ModAppearance? a, DetectedMod? found, OutfitMod? saved)
    {
        var lines = new List<string>();
        if (found is not null)
            lines.Add(found.Reason);
        if (a is not null)
        {
            lines.Add($"Parts: {string.Join(", ", AppearanceClassifier.Names(a.Categories))}");
            if (a.WinningFiles > 0)
                lines.Add($"{a.WinningFiles} of your character's loaded files come from this mod.");
            if (a.Version is { } v)
                lines.Add($"Version when saved: {v}");
            foreach (var p in a.SamplePaths.Take(5))
                lines.Add($"  {p}");
        }
        else
        {
            lines.Add("Saved before complete appearance capture; its parts are not known.");
        }

        if (saved is not null)
        {
            lines.Add($"Saved priority: {saved.Priority?.ToString(CultureInfo.InvariantCulture) ?? "-"}");
            if (saved.Options.Count > 0)
                lines.Add("Saved options: " + string.Join(" · ", saved.Options.Select(kv => $"{kv.Key}: {(kv.Value.Count == 0 ? "none" : string.Join(", ", kv.Value))}")));
        }

        return string.Join("\n", lines);
    }

    /// <summary>Customize+ and Simple Heels: what is captured, include toggles, recapture, open, and the saved profile's status.</summary>
    private void DrawExternal()
    {
        if (outfits.External is not { } ext || (ext.Body is null && ext.Heels is null))
            return;
        if (!ImGui.CollapsingHeader("Body scaling & heels###external", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        if (ext.Body is { } body)
        {
            ExternalRow("Customize+", ref includeBody, ext.BodyAvailable, bodyScale is not null, readingBody, BodySummary(), CaptureBody, body.Open,
                "Saves which templates are ticked in your active Customize+ profile (plus a merged copy of the bones as a fallback).\n"
                + "Wearing the outfit ticks those templates again in your own profile, so it stays editable; Undo puts the old ticks back.\n"
                + "Only if that profile or a ticked template was deleted is the saved copy applied as a temporary profile.");
            if (includeBody && bodyStatus is SavedProfileStatus.Modified or SavedProfileStatus.Renamed or SavedProfileStatus.Missing)
                ImGui.TextColored(Warn, bodyStatus switch
                {
                    SavedProfileStatus.Modified => "    The Customize+ profile was edited since; wearing this outfit ticks its saved templates, so those edits show.",
                    SavedProfileStatus.Renamed => "    The Customize+ profile was renamed since; it is still the one used.",
                    _ => "    The Customize+ profile was deleted since; wearing this outfit applies its saved copy as a temporary profile.",
                });
        }

        if (ext.Heels is { } h)
            ExternalRow("Simple Heels", ref includeHeels, ext.HeelsAvailable, heels is not null, readingHeels, HeelsSummary(), CaptureHeels, h.Open,
                "Saves the heel offset Simple Heels uses for what you wear now. A saved zero means \"no offset\";\n"
                + "an outfit without heels saved leaves Simple Heels as it is.");

        foreach (var g in gaps.Concat(new[] { bodyKept, heelsKept }.OfType<string>()))
            ImGui.TextColored(Warn, g);
    }

    private static void ExternalRow(string label, ref bool include, bool available, bool captured, bool reading, string summary, Action recapture, Action open, string help)
    {
        if (!available && !captured)
            ImGui.BeginDisabled();
        if (ImGui.Checkbox($"{label}##ext{label}", ref include) && include && available && !captured && !reading)
            recapture(); // ticked with nothing saved yet: read it now
        if (!available && !captured)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(help);
        ImGui.SameLine();
        ImGui.TextColored(captured ? Good : Dim, reading ? "reading…" : summary);
        if (available)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton($"Recapture##rx{label}"))
            {
                include = true;
                recapture();
            }

            ImGui.SameLine();
            if (ImGui.SmallButton($"Open##ox{label}"))
                open();
        }
    }

    private string BodySummary()
    {
        if (bodyScale is not { } b)
            return includeBody ? "not captured yet" : outfits.External?.BodyAvailable == true ? "not saved with this outfit" : "Customize+ not available";
        return b.State switch
        {
            ExternalCapture.Nothing => "no profile was active (wearing shows no body scaling)",
            _ => $"\"{b.ProfileName ?? "profile"}\": {b.Templates.Count} template{(b.Templates.Count == 1 ? "" : "s")}, {b.BoneCount} bones"
                 + (b.State == ExternalCapture.Partial ? " (partly captured)" : ""),
        };
    }

    private string HeelsSummary()
    {
        if (heels is not { } h)
            return includeHeels ? "not captured yet" : outfits.External?.HeelsAvailable == true ? "not saved with this outfit" : "Simple Heels not available";
        var text = h.Offset == 0 && !h.HasTemporaryOffset ? "no offset (saved as zero)" : $"offset {h.Offset.ToString("0.###", CultureInfo.InvariantCulture)}";
        if (h.HasTemporaryOffset)
            text += ", temporary offset";
        if (h.EmoteOffsets > 0)
            text += $", {h.EmoteOffsets} emote offset{(h.EmoteOffsets == 1 ? "" : "s")}";
        return text;
    }

    private static string CaptureHelp(AppearanceCategory c) => c switch
    {
        AppearanceCategory.Clothing => "Mods that change the gear you wear.",
        AppearanceCategory.Accessories => "Earrings, necklaces, bracelets, rings, glasses.",
        AppearanceCategory.Weapons => "Weapon and tool models.",
        AppearanceCategory.Hair => "Hairstyle models and textures (and hair physics files).",
        AppearanceCategory.Body => "Body models, body frameworks and their skeleton/attribute changes.",
        AppearanceCategory.BodyScaling => "Racial scaling mods (and Customize+, below).",
        AppearanceCategory.Face => "Face models, makeup and face textures.",
        AppearanceCategory.Skin => "Skin textures, tattoos and body materials.",
        AppearanceCategory.Eyes => "Eye textures, eyelashes and iris mods.",
        AppearanceCategory.RacialFeatures => "Ears, tails, horns and other racial features.",
        AppearanceCategory.NailsTeeth => "Nail and teeth mods.",
        AppearanceCategory.Dependencies => "Shared files the captured mods need (frameworks, common textures). Kept on, never switched off for other looks.",
        AppearanceCategory.Animations => "Idle, pose and emote mods. Tick this to pair the idle mods you have on with the outfit; off by default.",
        AppearanceCategory.Audio => "Sounds and voices. Off by default.",
        AppearanceCategory.Other => "Effects, UI and anything else on the character.",
        AppearanceCategory.AdvancedDyes => "Glamourer's advanced dyes.",
        AppearanceCategory.ModSettings => "The mods' option choices and priorities.",
        _ => string.Empty,
    };
}
