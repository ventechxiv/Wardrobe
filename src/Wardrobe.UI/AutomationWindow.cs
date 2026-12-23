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
/// Every job assignment in one place: global on/off and pause, what happens on jobs without an outfit, the last thing automation
/// did, and a table of job → outfit per profile with Edit and Remove. Glamourer automation that covers the same jobs is listed.
/// </summary>
public sealed class AutomationWindow : Window
{
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 ImageBg = new(0.09f, 0.09f, 0.11f, 1f);

    /// <summary>Profile filter: everything, rules for every character, or one profile.</summary>
    private const long AllProfiles = -1, EveryCharacter = -2;

    private readonly AutomationService automation;
    private readonly OutfitService outfits;
    private readonly ProfileService profiles;
    private readonly IJobCatalog catalog;
    private readonly OutfitPictures pictures;
    private readonly ITextureProvider textures;
    private readonly AutomateOutfitWindow editor;

    private long profileFilter = AllProfiles;
    private JobGroup? roleFilter;
    private IReadOnlyList<string> overlap = [];
    private IReadOnlyList<AutomationRule>? overlapFor;
    private string? message;
    private bool messageIsError;

    public AutomationWindow(AutomationService automation, OutfitService outfits, ProfileService profiles, IJobCatalog catalog, OutfitPictures pictures,
        ITextureProvider textures, AutomateOutfitWindow editor)
        : base("Outfit Automation Rules###WardrobeAutomation")
    {
        this.automation = automation;
        this.outfits = outfits;
        this.profiles = profiles;
        this.catalog = catalog;
        this.pictures = pictures;
        this.textures = textures;
        this.editor = editor;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(620, 380), MaximumSize = new Vector2(3000, 3000) };
        Size = new Vector2(780, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void Open()
    {
        message = null;
        overlapFor = null;
        IsOpen = true;
        BringToFront();
    }

    public override void Draw()
    {
        ExperimentalFeatures.Badge(ExperimentalFeature.JobAutomation, sameLine: false);
        DrawSettings();
        ImGui.Separator();
        DrawFilters();
        DrawTable();
    }

    private void DrawSettings()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var s = automation.Settings;
        var on = s.Enabled;
        if (ImGui.Checkbox("Automation on", ref on))
            Run(automation.SaveSettingsAsync(s with { Enabled = on }), null);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Off: job changes never change your outfit. Your rules are kept.");
        ImGui.SameLine();
        var paused = s.Paused;
        if (ImGui.Checkbox("Paused", ref paused))
            Run(automation.SaveSettingsAsync(s with { Paused = paused }), null);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Pause for now (for example while taking screenshots). Resume puts the current job's outfit on.");
        ImGui.SameLine();
        var canResume = s.Enabled;
        if (!canResume)
            ImGui.BeginDisabled();
        if (ImGui.Button("Resume Automation"))
            Run(ResumeAsync(), null);
        if (!canResume)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Unpause, forget any outfit you wore by hand, and wear the outfit for your current job now.");

        ImGui.SetNextItemWidth(260 * scale);
        if (ImGui.BeginCombo("On jobs without an outfit", FallbackName(s.Fallback)))
        {
            foreach (var f in Enum.GetValues<AutomationFallback>())
                if (ImGui.Selectable(FallbackName(f), s.Fallback == f))
                    Run(automation.SaveSettingsAsync(s with { Fallback = f }), null);
            ImGui.EndCombo();
        }

        if (s.Fallback == AutomationFallback.DefaultOutfit)
        {
            ImGui.SetNextItemWidth(260 * scale);
            var current = s.DefaultOutfitId is { } d ? outfits.Outfits.FirstOrDefault(o => o.Id == d)?.Name ?? "(deleted)" : "Choose an outfit";
            if (ImGui.BeginCombo("Default outfit", current))
            {
                foreach (var o in outfits.Outfits.OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase))
                    if (ImGui.Selectable($"{o.Name}##def{o.Id}", s.DefaultOutfitId == o.Id))
                        Run(automation.SaveSettingsAsync(s with { DefaultOutfitId = o.Id }), null);
                ImGui.EndCombo();
            }
        }

        if (automation.ManualOutfitId is { } manual)
            ImGui.TextColored(Dim, $"You wore \"{outfits.Outfits.FirstOrDefault(o => o.Id == manual)?.Name ?? "an outfit"}\" by hand: "
                                   + "automation waits for your next job change (or Resume).");
        if (automation.Pending is { } p)
            ImGui.TextColored(Dim, $"Waiting to apply the outfit for {(p.Job == 0 ? "your job after login" : automation.JobName(p.Job))}…");
        if (automation.Status is { } st)
            ImGui.TextColored(st.IsError ? Bad : Dim, $"{st.At.LocalDateTime:t}  {st.Text}");
        if (message is { } m)
            ImGui.TextColored(messageIsError ? Bad : Good, m);

        if (!ReferenceEquals(overlapFor, automation.Rules))
        {
            overlapFor = automation.Rules;
            overlap = automation.GlamourerOverlap(automation.Rules.Where(r => r.Enabled).SelectMany(r => r.JobIds));
        }

        foreach (var w in overlap)
            ImGui.TextColored(Warn, w);
    }

    private async Task ResumeAsync()
    {
        if (automation.Settings.Paused)
            await automation.SaveSettingsAsync(automation.Settings with { Paused = false }).ConfigureAwait(false);
        automation.Resume();
    }

    private static string FallbackName(AutomationFallback f) => f switch
    {
        AutomationFallback.DefaultOutfit => "Wear a default outfit",
        AutomationFallback.RestoreBefore => "Restore my look from before automation",
        _ => "Keep what I am wearing",
    };

    private void DrawFilters()
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.SetNextItemWidth(200 * scale);
        var profileLabel = profileFilter switch
        {
            AllProfiles => "All profiles",
            EveryCharacter => "Every character",
            var id => profiles.Profiles.FirstOrDefault(p => p.Id == id)?.Name ?? "(deleted profile)",
        };
        if (ImGui.BeginCombo("Profile##autoprofile", profileLabel))
        {
            if (ImGui.Selectable("All profiles", profileFilter == AllProfiles))
                profileFilter = AllProfiles;
            if (ImGui.Selectable("Every character", profileFilter == EveryCharacter))
                profileFilter = EveryCharacter;
            foreach (var p in profiles.Profiles)
                if (ImGui.Selectable($"{p.Name}##fp{p.Id}", profileFilter == p.Id))
                    profileFilter = p.Id;
            ImGui.EndCombo();
        }

        ImGui.SameLine();
        ImGui.SetNextItemWidth(200 * scale);
        if (ImGui.BeginCombo("Role##autorole", roleFilter is { } g ? Jobs.GroupName(g) : "All roles"))
        {
            if (ImGui.Selectable("All roles", roleFilter is null))
                roleFilter = null;
            foreach (var group in Enum.GetValues<JobGroup>())
                if (ImGui.Selectable(Jobs.GroupName(group), roleFilter == group))
                    roleFilter = group;
            ImGui.EndCombo();
        }
    }

    private void DrawTable()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var byId = catalog.Jobs.ToDictionary(j => j.Id);
        var rows = automation.Rules
            .Where(r => profileFilter switch { AllProfiles => true, EveryCharacter => r.ProfileId is null, var id => r.ProfileId == id })
            .SelectMany(r => r.JobIds.Select(j => (Job: byId.GetValueOrDefault(j), JobId: j, Rule: r)))
            .Where(x => roleFilter is null || x.Job?.Group == roleFilter)
            .OrderBy(x => x.Job?.Group ?? JobGroup.BaseClass).ThenBy(x => x.Job?.SortOrder ?? int.MaxValue).ThenBy(x => x.Rule.ProfileId ?? -1)
            .ToList();

        if (automation.Rules.Count == 0)
        {
            ImGui.Spacing();
            ImGui.TextWrapped("No automation yet. Open the menu next to an outfit's Wear This button and choose \"Wear for a job…\".");
            return;
        }

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingFixedFit;
        if (!ImGui.BeginTable("##automation", 7, flags, new Vector2(0, ImGui.GetContentRegionAvail().Y)))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("##icon", ImGuiTableColumnFlags.WidthFixed, 28 * scale);
        ImGui.TableSetupColumn("Job", ImGuiTableColumnFlags.WidthFixed, 130 * scale);
        ImGui.TableSetupColumn("Outfit", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Profile", ImGuiTableColumnFlags.WidthFixed, 120 * scale);
        ImGui.TableSetupColumn("On", ImGuiTableColumnFlags.WidthFixed, 30 * scale);
        ImGui.TableSetupColumn("##edit", ImGuiTableColumnFlags.WidthFixed, 40 * scale);
        ImGui.TableSetupColumn("##remove", ImGuiTableColumnFlags.WidthFixed, 60 * scale);
        ImGui.TableHeadersRow();

        var thumb = new Vector2(24 * scale, 32 * scale);
        foreach (var (job, jobId, rule) in rows)
        {
            ImGui.PushID($"{rule.Id}-{jobId}");
            ImGui.TableNextRow();
            var outfit = outfits.Outfits.FirstOrDefault(o => o.Id == rule.OutfitId);

            ImGui.TableNextColumn();
            if (job is { Icon: not 0 } && textures.GetFromGameIcon(new GameIconLookup(job.Icon)).GetWrapOrDefault() is { } icon)
                ImGui.Image(icon.Handle, new Vector2(24 * scale));

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(job is null ? $"Job {jobId}" : AutomateOutfitWindow.Capitalise(job.Name));

            ImGui.TableNextColumn();
            var start = ImGui.GetCursorScreenPos();
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(start, start + thumb, ImGui.GetColorU32(ImageBg), 3f * scale);
            if (outfit is not null && pictures.Get(outfit) is { } tex)
            {
                var (offset, size) = GalleryLayout.Fit(tex.Width, tex.Height, thumb);
                draw.AddImage(tex.Handle, start + offset, start + offset + size);
            }

            ImGui.Dummy(thumb);
            ImGui.SameLine();
            ImGui.TextColored(rule.Enabled ? new Vector4(1, 1, 1, 1) : Dim, outfit?.Name ?? "(deleted outfit)");

            ImGui.TableNextColumn();
            ImGui.TextColored(Dim, rule.ProfileId is { } pid ? profiles.Profiles.FirstOrDefault(p => p.Id == pid)?.Name ?? "(deleted)" : "Every character");

            ImGui.TableNextColumn();
            var enabled = rule.Enabled;
            if (ImGui.Checkbox("##on", ref enabled))
                SetEnabled(rule, enabled);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(rule.JobIds.Count > 1
                    ? $"Turns the whole rule on or off ({Jobs.Describe(rule.JobIds, catalog.Jobs, 8)})."
                    : "Turn this rule on or off without deleting it.");

            ImGui.TableNextColumn();
            if (outfit is null)
                ImGui.BeginDisabled();
            if (ImGui.SmallButton("Edit") && outfit is not null)
                editor.Open(outfit, rule.ProfileId, useProfileId: true);
            if (outfit is null)
                ImGui.EndDisabled();

            ImGui.TableNextColumn();
            if (ImGui.SmallButton("Remove"))
                Run(automation.RemoveJobAsync(rule.Id, jobId), $"Removed {automation.JobName(jobId)}");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Removes this job from the rule. The outfit itself is kept.");
            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private void SetEnabled(AutomationRule rule, bool enabled)
    {
        var changed = rule with { Enabled = enabled, UpdatedAt = DateTimeOffset.Now };
        if (enabled && automation.Conflicts(changed) is { Count: > 0 } c)
        {
            message = $"{string.Join(", ", c.Select(x => automation.JobName(x.Job)).Distinct())} already "
                      + $"{(c.Count == 1 ? "has" : "have")} an enabled outfit. Edit this rule to replace that assignment.";
            messageIsError = true;
            return;
        }

        Run(automation.SaveRuleAsync(changed, replace: false), null);
    }

    private void Run(Task task, string? success)
    {
        message = null;
        task.ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                message = t.Exception?.GetBaseException().Message ?? "Failed.";
                messageIsError = true;
            }
            else if (success is not null)
            {
                message = success;
                messageIsError = false;
            }
        }, TaskScheduler.Default);
    }
}
