using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Wardrobe.Contracts.Automation;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Automation;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Profiles;

namespace Wardrobe.UI;

/// <summary>
/// "Outfit Automation" for one outfit: which jobs put it on, for which character profile, and how it behaves. Saving never takes a job
/// away from another outfit without asking (Replace Assignment / Cancel).
/// </summary>
public sealed class AutomateOutfitWindow : Window
{
    private const string ReplacePopup = "Replace assignment?###wardrobeAutomationReplace";
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Chip = new(0.2f, 0.2f, 0.24f, 1f);
    private static readonly Vector4 ChipOn = new(0.24f, 0.45f, 0.32f, 1f);
    private static readonly Vector4 ImageBg = new(0.09f, 0.09f, 0.11f, 1f);

    private readonly AutomationService automation;
    private readonly OutfitService outfits;
    private readonly ProfileService profiles;
    private readonly IJobCatalog catalog;
    private readonly OutfitPictures pictures;
    private readonly ITextureProvider textures;

    private long outfitId;
    private long? scope;
    private long ruleId;
    private DateTimeOffset createdAt;
    private bool enabled = true;
    private bool applyOnLogin = true;
    private bool deferInCombat = true;
    private bool respectManual = true;
    private HashSet<uint> chosen = [];
    private IReadOnlyList<(uint Job, AutomationRule Rule)> conflicts = [];
    private IReadOnlyList<string> overlap = [];
    private bool askReplace;
    private bool saving;
    private string? message;
    private bool messageIsError;

    public AutomateOutfitWindow(AutomationService automation, OutfitService outfits, ProfileService profiles, IJobCatalog catalog, OutfitPictures pictures,
        ITextureProvider textures)
        : base("Outfit Automation###WardrobeAutomateOutfit")
    {
        this.automation = automation;
        this.outfits = outfits;
        this.profiles = profiles;
        this.catalog = catalog;
        this.pictures = pictures;
        this.textures = textures;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(520, 420), MaximumSize = new Vector2(3000, 3000) };
        Size = new Vector2(720, 820);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>Opens the editor for an outfit. Without <paramref name="profileId"/> the outfit's own profile (or the active one) is used.</summary>
    public void Open(Outfit outfit, long? profileId = null, bool useProfileId = false)
    {
        outfitId = outfit.Id;
        scope = useProfileId ? profileId : outfit.ProfileId ?? profiles.Active?.Id;
        LoadScope();
        message = null;
        askReplace = false; // a question left open was about the earlier outfit
        opened++;
        saving = false;
        IsOpen = true;
        BringToFront();
    }

    private volatile int opened; // a save started for an earlier outfit leaves this one's window alone

    private void LoadScope()
    {
        var rule = automation.RulesFor(outfitId).FirstOrDefault(r => r.ProfileId == scope);
        ruleId = rule?.Id ?? 0;
        createdAt = rule?.CreatedAt ?? DateTimeOffset.Now;
        enabled = rule?.Enabled ?? true;
        applyOnLogin = rule?.ApplyOnLogin ?? true;
        deferInCombat = rule?.DeferInCombat ?? true;
        respectManual = rule?.RespectManual ?? true;
        chosen = rule?.JobIds.ToHashSet() ?? [];
        RefreshOverlap();
    }

    private void RefreshOverlap() => overlap = automation.GlamourerOverlap(chosen);

    private AutomationRule Draft() => new(ruleId, outfitId, scope, AutomationTrigger.Job, chosen.Order().ToList(), enabled, applyOnLogin, deferInCombat,
        respectManual, 0, createdAt, DateTimeOffset.Now);

    public override void Draw()
    {
        var scale = ImGuiHelpers.GlobalScale;
        if (outfits.Outfits.FirstOrDefault(o => o.Id == outfitId) is not { } outfit)
        {
            ImGui.TextColored(Dim, "This outfit no longer exists.");
            return;
        }

        ExperimentalFeatures.Badge(ExperimentalFeature.JobAutomation, sameLine: false);

        // Header: picture, name, enable.
        var thumb = new Vector2(60 * scale, 80 * scale);
        var start = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + thumb, ImGui.GetColorU32(ImageBg), 4f * scale);
        if (pictures.Get(outfit) is { } tex)
        {
            var (offset, size) = GalleryLayout.Fit(tex.Width, tex.Height, thumb);
            draw.AddImage(tex.Handle, start + offset, start + offset + size);
        }

        ImGui.Dummy(thumb);
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.TextUnformatted(outfit.Name);
        ImGui.Checkbox("Automation enabled", ref enabled);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Turn off to keep these job assignments without using them.");
        DrawScope();
        ImGui.EndGroup();
        ImGui.Separator();

        // Jobs.
        ImGui.TextUnformatted("Apply when switching to:");
        ImGui.SameLine();
        if (ImGui.SmallButton("Clear all"))
        {
            chosen.Clear();
            RefreshOverlap();
        }

        var footer = ImGui.GetFrameHeightWithSpacing() * 6 + ImGui.GetTextLineHeightWithSpacing() * (3 + overlap.Count * 2);
        if (ImGui.BeginChild("##jobs", new Vector2(0, MathF.Max(120 * scale, ImGui.GetContentRegionAvail().Y - footer)), true))
            DrawJobs(outfit);
        ImGui.EndChild();

        // Behaviour.
        ImGui.Checkbox("Apply on login", ref applyOnLogin);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("When you log in on one of these jobs, wear this outfit once the character has loaded.");
        ImGui.Checkbox("Wait until combat ends", ref deferInCombat);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Job changes during combat are put on hold and applied once combat ends.");
        ImGui.Checkbox("Respect outfits I wear by hand until my next job change", ref respectManual);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("When off, Wardrobe puts this outfit back after a zone change even if you wore another outfit by hand.");

        ImGui.TextWrapped($"Assigned jobs: {(chosen.Count == 0 ? "none" : Jobs.Describe(chosen, catalog.Jobs, 8))}");
        foreach (var w in overlap)
            ImGui.TextColored(Warn, w);
        if (message is { } m)
            ImGui.TextColored(messageIsError ? Bad : Good, m);

        // Actions.
        var none = chosen.Count == 0 || saving;
        if (none)
            ImGui.BeginDisabled();
        if (ImGui.Button("Save Automation"))
            Save(false);
        if (none)
            ImGui.EndDisabled();
        if (chosen.Count == 0 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Choose at least one job, or use Remove Automation.");
        if (ruleId != 0)
        {
            ImGui.SameLine();
            if (ImGui.Button("Remove Automation"))
                Run(automation.RemoveRuleAsync(ruleId), "Automation removed", close: true);
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
            IsOpen = false;

        DrawReplacePopup(outfit);
    }

    private void DrawScope()
    {
        var label = scope is { } id ? profiles.Profiles.FirstOrDefault(p => p.Id == id)?.Name ?? "(deleted profile)" : "Every character";
        ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
        if (ImGui.BeginCombo("For", label))
        {
            if (ImGui.Selectable("Every character", scope is null))
            {
                scope = null;
                LoadScope();
            }

            foreach (var p in profiles.Profiles)
                if (ImGui.Selectable($"{p.Name}##scope{p.Id}", scope == p.Id))
                {
                    scope = p.Id;
                    LoadScope();
                }

            ImGui.EndCombo();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Rules belong to a character profile. A profile's own rule wins over a rule for every character.");
    }

    private void DrawJobs(Outfit outfit)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var icon = new Vector2(24 * scale);
        var chipWidth = 70 * scale;
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var others = automation.Rules.Where(r => r.Id != ruleId && r.ProfileId == scope && r.Enabled)
            .SelectMany(r => r.JobIds.Select(j => (j, r.OutfitId))).GroupBy(x => x.j).ToDictionary(g => g.Key, g => g.First().OutfitId);

        // Group name and "Select all" sit in a column to the left of the chips, so every group (combat jobs, limited jobs, crafters,
        // gatherers and base classes without a job stone) fits in the box without scrolling at the usual window size.
        var labelWidth = 150 * scale;
        foreach (var group in catalog.Jobs.GroupBy(j => j.Group).OrderBy(g => g.Key))
        {
            ImGui.PushID((int)group.Key);
            ImGui.BeginGroup();
            ImGui.TextColored(Dim, Jobs.GroupName(group.Key));
            var ids = group.Select(j => j.Id).ToList();
            var all = ids.All(chosen.Contains);
            if (ImGui.SmallButton(all ? "Clear" : "Select all"))
            {
                if (all)
                    chosen.ExceptWith(ids);
                else
                    chosen.UnionWith(ids);
                RefreshOverlap();
            }

            ImGui.EndGroup();
            ImGui.SameLine(labelWidth);

            ImGui.BeginGroup();
            var avail = ImGui.GetContentRegionAvail().X;
            var perRow = Math.Max(1, (int)((avail + gap) / (chipWidth + gap)));
            var n = 0;
            foreach (var job in group.OrderBy(j => j.SortOrder))
            {
                if (n++ % perRow != 0)
                    ImGui.SameLine();
                DrawChip(job, icon, chipWidth, others.TryGetValue(job.Id, out var other) ? other : null);
            }

            ImGui.EndGroup();
            ImGui.PopID();
            ImGui.Separator();
        }
    }

    private void DrawChip(GameJob job, Vector2 icon, float width, long? otherOutfit)
    {
        var on = chosen.Contains(job.Id);
        var size = new Vector2(width, icon.Y + 4 * ImGuiHelpers.GlobalScale);
        var pos = ImGui.GetCursorScreenPos();
        ImGui.PushStyleColor(ImGuiCol.Button, on ? ChipOn : Chip);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, on ? ChipOn * 1.2f : Chip * 1.4f);
        if (ImGui.Button($"##job{job.Id}", size))
        {
            if (!chosen.Remove(job.Id))
                chosen.Add(job.Id);
            RefreshOverlap();
        }

        ImGui.PopStyleColor(2);
        if (ImGui.IsItemHovered())
        {
            var other = otherOutfit is { } o ? outfits.Outfits.FirstOrDefault(x => x.Id == o)?.Name : null;
            ImGui.SetTooltip(other is null ? Capitalise(job.Name) : $"{Capitalise(job.Name)}\nCurrently assigned to \"{other}\"");
        }

        var draw = ImGui.GetWindowDrawList();
        var pad = 2 * ImGuiHelpers.GlobalScale;
        if (job.Icon != 0 && textures.GetFromGameIcon(new GameIconLookup(job.Icon)).GetWrapOrDefault() is { } tex)
            draw.AddImage(tex.Handle, pos + new Vector2(pad * 2, pad), pos + new Vector2(pad * 2, pad) + icon);
        var textPos = pos + new Vector2(pad * 4 + icon.X, (size.Y - ImGui.GetTextLineHeight()) / 2);
        draw.AddText(textPos, ImGui.GetColorU32(otherOutfit is not null && !on ? Dim : new Vector4(1, 1, 1, 1)), job.Abbreviation);
        if (otherOutfit is not null)
            draw.AddCircleFilled(pos + new Vector2(width - 6 * ImGuiHelpers.GlobalScale, 6 * ImGuiHelpers.GlobalScale), 2.5f * ImGuiHelpers.GlobalScale,
                ImGui.GetColorU32(Warn));
    }

    private void Save(bool replace)
    {
        var draft = Draft();
        if (!replace)
        {
            conflicts = automation.Conflicts(draft);
            if (conflicts.Count > 0)
            {
                askReplace = true;
                return;
            }
        }

        Run(automation.SaveRuleAsync(draft, replace), "Automation saved", close: true);
    }

    private void DrawReplacePopup(Outfit outfit)
    {
        if (askReplace && !ImGui.IsPopupOpen(ReplacePopup))
            ImGui.OpenPopup(ReplacePopup);
        if (!ImGui.BeginPopupModal(ReplacePopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        foreach (var (job, rule) in conflicts)
        {
            var current = outfits.Outfits.FirstOrDefault(o => o.Id == rule.OutfitId)?.Name ?? "another outfit";
            ImGui.TextUnformatted($"{automation.JobName(job)} is currently assigned to \"{current}\". Replace with \"{outfit.Name}\"?");
        }

        ImGui.TextColored(Dim, "The other outfits keep their remaining jobs.");
        if (ImGui.Button("Replace Assignment"))
        {
            askReplace = false;
            ImGui.CloseCurrentPopup();
            Save(true);
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            askReplace = false;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void Run(Task task, string success, bool close)
    {
        saving = true;
        message = null;
        var mine = opened;
        task.ContinueWith(t =>
        {
            if (mine != opened)
                return;
            saving = false;
            if (t.IsFaulted)
            {
                message = t.Exception?.GetBaseException().Message ?? "Failed.";
                messageIsError = true;
            }
            else
            {
                message = success;
                messageIsError = false;
                if (close)
                    IsOpen = false;
            }
        }, TaskScheduler.Default);
    }

    internal static string Capitalise(string s) => string.Join(' ', s.Split(' ').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]));
}
