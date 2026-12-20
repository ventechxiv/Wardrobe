using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Wardrobe.UI;

/// <summary>Features marked "Experimental" in the UI.</summary>
public enum ExperimentalFeature
{
    Studio,
    BackgroundRemoval,
    JobAutomation,
    WearForEveryone,
    ChangeItemApply,
}

/// <summary>
/// The one place that says which features are experimental: built, but not yet checked in game (the open items in docs/STATUS.md).
/// Marking is presentation only: nothing is disabled or hidden. When a feature is confirmed in game, remove it from
/// <see cref="Notes"/> and every badge and tooltip note for it disappears.
/// </summary>
public static class ExperimentalFeatures
{
    private static readonly Vector4 BadgeColour = new(0.85f, 0.65f, 1f, 1f);

    /// <summary>Experimental features and what isn't confirmed yet, shown in the badge's tooltip.</summary>
    private static readonly IReadOnlyDictionary<ExperimentalFeature, string> Notes = new Dictionary<ExperimentalFeature, string>
    {
        [ExperimentalFeature.Studio] = "Wardrobe Studio hasn't been checked in game yet: cards, presets, framing and Standardize Portraits.",
        [ExperimentalFeature.BackgroundRemoval] = "Background removal hasn't been checked in game yet: the model download, removal and applying the result.",
        [ExperimentalFeature.JobAutomation] = "Job automation hasn't been fully checked in game yet: job and gearset changes, login, combat and zoning.",
        [ExperimentalFeature.WearForEveryone] = "\"Wear for everyone\" hasn't been checked in game yet, including whether other players see it through a sync plugin.",
        [ExperimentalFeature.ChangeItemApply] = "Applying a changed item hasn't been fully checked in game yet: the look after wearing, and Penumbra reloads.",
    };

    public static bool IsExperimental(ExperimentalFeature feature) => Notes.ContainsKey(feature);

    /// <summary>The tooltip line for an experimental feature, or null.</summary>
    public static string? Note(ExperimentalFeature feature)
        => Notes.TryGetValue(feature, out var note) ? $"Experimental: {note} It works the same; it just hasn't been confirmed yet." : null;

    /// <summary>A small "Experimental" label on the same line as the previous item, with the note as its tooltip.</summary>
    public static void Badge(ExperimentalFeature feature, bool sameLine = true)
    {
        if (Note(feature) is not { } note)
            return;
        if (sameLine)
            ImGui.SameLine();
        ImGui.TextColored(BadgeColour, "Experimental");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(note);
    }

    /// <summary><paramref name="tooltip"/> with the experimental note added, for items where an inline badge would not fit.</summary>
    public static string WithNote(ExperimentalFeature feature, string tooltip)
        => Note(feature) is { } note ? $"{tooltip}\n\n{note}" : tooltip;

    /// <summary>A menu item label with "(Experimental)" added; the ## part keeps the item's ID the same either way.</summary>
    public static string MenuLabel(ExperimentalFeature feature, string label)
        => IsExperimental(feature) ? $"{label}  (Experimental)###{label}" : label;
}
