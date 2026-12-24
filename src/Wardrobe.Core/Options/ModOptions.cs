using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Contracts.Priority;
using Wardrobe.Core.Priority;

namespace Wardrobe.Core.Options;

/// <summary>One option group as the mod details show it. <see cref="Current"/> is null when the choice is not known.</summary>
public sealed record OptionGroupView(string Name, OptionGroupType Type, IReadOnlyList<string> Options, IReadOnlyList<string>? Current, string? ReadOnlyReason)
{
    public bool Editable => ReadOnlyReason is null;
}

/// <summary>A mod's options and the choices in effect in the local player's collection.</summary>
public sealed record ModOptionsView(
    ModId Mod,
    CollectionInfo? Collection,
    IReadOnlyList<OptionGroupView> Groups,
    bool Enabled,
    bool Configured,
    bool Inherited,
    bool Temporary,
    bool AlwaysOn)
{
    /// <summary>More groups than this make the section collapsible, with a filter box.</summary>
    public const int ManyGroups = 5;

    public bool IsLong => Groups.Count > ManyGroups;
}

/// <summary>Pure helpers for showing and picking options.</summary>
public static class ModOptions
{
    public const string NotSupported = "Wardrobe can't work out what this kind of group changes.";
    public const string DuplicateNames = "Two choices in this group have the same name.";
    public const string UnknownDefaults = "Wardrobe can't read what this mod chooses by default.";

    /// <summary>Groups with something to choose, in the author's order, with the current choice or the mod's defaults.</summary>
    public static ModOptionsView Build(ModId mod, CollectionInfo? collection, IReadOnlyList<ModOptionGroup> groups, ModSettings? settings,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? defaults, bool alwaysOn)
        => new(mod, collection,
            groups.Where(HasChoice).Select(g => View(g, settings, defaults)).ToList(),
            settings?.Enabled ?? false, settings is not null, settings?.Inherited ?? false, settings?.Temporary ?? false, alwaysOn);

    /// <summary>A dropdown needs two entries; checkboxes need one.</summary>
    public static bool HasChoice(ModOptionGroup group) => group.Options.Count > (group.Type == OptionGroupType.Single ? 1 : 0);

    private static OptionGroupView View(ModOptionGroup g, ModSettings? settings, IReadOnlyDictionary<string, IReadOnlyList<string>>? defaults)
    {
        var current = Current(g, settings, defaults);
        var reason = g.Type is not (OptionGroupType.Single or OptionGroupType.Multi) ? NotSupported
            : g.Options.Distinct(StringComparer.Ordinal).Count() != g.Options.Count ? DuplicateNames
            // Switching one checkbox sends the whole group, so the others have to be known.
            : g.Type == OptionGroupType.Multi && current is null ? UnknownDefaults
            : null;
        return new OptionGroupView(g.Name, g.Type, g.Options, current, reason);
    }

    private static IReadOnlyList<string>? Current(ModOptionGroup g, ModSettings? settings, IReadOnlyDictionary<string, IReadOnlyList<string>>? defaults)
    {
        // Same rule as ActiveResources.Selection: no stored choices at all means the mod's defaults.
        var source = settings is { SelectedOptions.Count: > 0 } ? settings.SelectedOptions : defaults;
        if (source?.TryGetValue(g.Name, out var chosen) == true)
            return g.Options.Where(o => chosen.Contains(o, StringComparer.Ordinal)).ToList();
        return settings is { SelectedOptions.Count: > 0 } && g.Type != OptionGroupType.Single ? [] : null;
    }

    /// <summary>The group's options after ticking or unticking one checkbox, in the author's order. Empty = every box cleared.</summary>
    public static IReadOnlyList<string> Toggle(OptionGroupView group, string option, bool on)
        => group.Options.Where(o => o == option ? on : group.Current?.Contains(o, StringComparer.Ordinal) == true).ToList();

    /// <summary>The same options are chosen, in any order. Unknown only equals unknown.</summary>
    public static bool Same(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
        => a is null || b is null ? a is null && b is null : a.ToHashSet(StringComparer.Ordinal).SetEquals(b);

    public static bool SameSelection(IReadOnlyDictionary<string, IReadOnlyList<string>> a, IReadOnlyDictionary<string, IReadOnlyList<string>> b)
        => a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var o) && Same(kv.Value, o));

    /// <summary>The selection with one group replaced.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> With(IReadOnlyDictionary<string, IReadOnlyList<string>> selection, string group,
        IReadOnlyList<string> choice)
        => new Dictionary<string, IReadOnlyList<string>>(selection) { [group] = choice };

    public static string Describe(IReadOnlyList<string>? choice)
        => choice is null ? "unknown" : choice.Count == 0 ? "none" : string.Join(", ", choice);

    /// <summary>
    /// Saved outfits that would change this mod's options back when worn. Always-on mods keep theirs, so they have none.
    /// </summary>
    public static IReadOnlyList<string> OutfitsWithOtherOptions(IEnumerable<Outfit> outfits, ModOptionsView view)
    {
        if (view.AlwaysOn)
            return [];
        var names = new List<string>();
        foreach (var outfit in outfits)
        {
            // Outfits from before snapshots switch mods on and set their options.
            var parts = outfit.Snapshot?.Parts ?? LookParts.EnabledMods | LookParts.ModOptions;
            if ((parts & LookParts.ModOptions) == 0 || (!view.Enabled && (parts & LookParts.EnabledMods) == 0))
                continue;
            if (outfit.Mods.FirstOrDefault(m => m.Mod == view.Mod) is { } saved
                && view.Groups.Any(g => g.Current is not null && saved.Options.TryGetValue(g.Name, out var wanted) && !Same(wanted, g.Current)))
                names.Add(outfit.Name);
        }

        return names;
    }
}

public enum OptionDecisionKind
{
    /// <summary>The mod is off: only the choice is saved.</summary>
    Save,

    /// <summary>Nothing to ask about.</summary>
    Apply,

    /// <summary>The mod already wins the new conflicts, but takes files from a protected mod or has side effects.</summary>
    AskTakesOver,

    /// <summary>The mod loses or ties a new conflict, so the new option may not show.</summary>
    AskLoses,

    /// <summary>The mod is on, but its files for these options are not known, so conflicts can't be checked.</summary>
    AskUnknown,
}

/// <summary>What "Switch and make it win" can do.</summary>
public enum MakeWin
{
    NotNeeded,
    Available,

    /// <summary>A protection stands in the way; the user can override it and look again.</summary>
    NeedsOverride,
    Impossible,

    /// <summary>Smart Priority, or its "last selected wins" rule, is switched off.</summary>
    TurnedOff,
}

/// <summary>Files the new options share with another enabled mod that the current options don't.</summary>
public sealed record NewConflict(ModId Mod, string Name, int Priority, bool? OtherWins, IReadOnlyList<string> Paths, IReadOnlyList<ProtectionKind> Protections,
    IReadOnlyList<string> SideEffects)
{
    /// <summary>Taking these files deserves a question even though the mod already wins them.</summary>
    public bool TakesOver => OtherWins == false && (Protections.Count > 0 || SideEffects.Count > 0);
}

public sealed record OptionDecision(OptionDecisionKind Kind, IReadOnlyList<NewConflict> Conflicts, MakeWin MakeWin, PriorityPlan? Plan)
{
    public bool MustAsk => Kind is OptionDecisionKind.AskTakesOver or OptionDecisionKind.AskLoses or OptionDecisionKind.AskUnknown;
    public IEnumerable<NewConflict> Lost => Conflicts.Where(c => c.OtherWins != false);
    public IEnumerable<NewConflict> TakenOver => Conflicts.Where(c => c.TakesOver);
}

/// <summary>Compares the plan for the current options with the plan for the new ones. Pure; changes nothing.</summary>
public static class OptionDecider
{
    public static readonly OptionDecision ModOff = new(OptionDecisionKind.Save, [], MakeWin.NotNeeded, null);
    public static readonly OptionDecision Unknown = new(OptionDecisionKind.AskUnknown, [], MakeWin.NotNeeded, null);

    /// <param name="request">The mod as it is now; its settings must be on.</param>
    public static OptionDecision Decide(PlanRequest request, string group, IReadOnlyList<string> choice, SmartPrioritySettings settings)
    {
        if (request.Settings is not { Enabled: true } now)
            return ModOff;

        var selection = ActiveResources.Selection(now, request.Contents);
        if (!Known(request.Contents, group, choice) || !Known(request.Contents, group, selection.GetValueOrDefault(group) ?? []))
            return Unknown;

        var before = SmartPriorityPlanner.Plan(request);
        var after = SmartPriorityPlanner.Plan(request with { Settings = now with { SelectedOptions = ModOptions.With(selection, group, choice) } });
        var old = before.Conflicts.ToDictionary(c => c.Mod, c => c.SharedPaths.ToHashSet(StringComparer.Ordinal));

        var conflicts = new List<NewConflict>();
        foreach (var c in after.Conflicts)
        {
            var paths = old.TryGetValue(c.Mod, out var had) ? c.SharedPaths.Where(p => !had.Contains(p)).ToList() : c.SharedPaths;
            if (paths.Count > 0)
                conflicts.Add(new NewConflict(c.Mod, c.Name, c.Priority, c.OtherWinsNow, paths, c.Protections, Effects(c, paths)));
        }

        var kind = conflicts.Any(c => c.OtherWins != false) ? OptionDecisionKind.AskLoses
            : conflicts.Any(c => c.TakesOver) ? OptionDecisionKind.AskTakesOver
            : OptionDecisionKind.Apply;
        var win = kind != OptionDecisionKind.AskLoses ? MakeWin.NotNeeded
            : settings is not { Enabled: true, LastSelectedWins: true } ? MakeWin.TurnedOff
            : after.Outcome switch
            {
                PlanOutcome.RaisePriority => MakeWin.Available,
                PlanOutcome.Blocked => MakeWin.NeedsOverride,
                _ => MakeWin.Impossible,
            };
        return new OptionDecision(kind, conflicts, win, after);
    }

    private static bool Known(ModContents contents, string group, IReadOnlyList<string> options)
        => contents.Options.Any(o => o.Group == group) && options.All(name => contents.Options.Any(o => o.Group == group && o.Option == name));

    private static List<string> Effects(ResourceConflict c, IReadOnlyList<string> paths)
    {
        var list = new List<string>();
        if (paths.Count(p => c.SharedDependencyPaths.Contains(p)) is > 0 and var shared)
            list.Add($"{shared} body, skin or shared file(s), which can change more than this outfit");
        if (paths.Count(p => c.CrossSlotPaths.Contains(p)) is > 0 and var other)
            list.Add($"{other} file(s) of another equipment slot");
        return list;
    }
}

/// <summary>The last option change, kept for this session only.</summary>
public sealed record OptionChange(
    ModId Mod,
    string ModName,
    CollectionInfo Collection,
    string Group,
    IReadOnlyList<string>? Before,
    // The mod had no settings of its own: it inherited them, or was never configured.
    bool WasInherited,
    ModSettings After,
    PriorityRaise? Raise);

/// <summary>What undo will do. Everything the user changed since is listed in <see cref="Skipped"/> and left alone.</summary>
public sealed record OptionUndoPlan(bool RestoreGroup, bool LowerPriority, bool Inherit, IReadOnlyList<string> Skipped)
{
    public bool Nothing => !RestoreGroup && !LowerPriority && !Inherit;
}

public static class OptionUndoPlanner
{
    public static OptionUndoPlan Plan(OptionChange change, ModSettings? now)
    {
        var skipped = new List<string>();
        if (now is null || now.Inherited)
            return new(false, false, false, [$"{change.ModName} no longer has its own settings"]);

        var chosen = now.SelectedOptions.GetValueOrDefault(change.Group);
        var groupUntouched = ModOptions.Same(chosen, change.After.SelectedOptions.GetValueOrDefault(change.Group));
        var alreadyBack = !groupUntouched && change.Before is not null && ModOptions.Same(chosen, change.Before);
        if (!groupUntouched && !alreadyBack)
            skipped.Add($"{change.Group} (now {ModOptions.Describe(chosen)})");

        var lower = false;
        if (change.Raise is { } raise && now.Priority != raise.From)
        {
            lower = now.Priority == raise.To;
            if (!lower)
                skipped.Add($"the priority (now {now.Priority})");
        }

        // Inheriting again drops all of the mod's own settings, so only when nothing else was changed since.
        var untouched = groupUntouched && now.Enabled == change.After.Enabled && now.Priority == change.After.Priority
                        && ModOptions.SameSelection(now.SelectedOptions, change.After.SelectedOptions);
        var inherit = change.WasInherited && untouched;
        if (change.WasInherited && !inherit && skipped.Count == 0)
            skipped.Add("its other settings, so it keeps its own settings in this collection");
        return new(groupUntouched && change.Before is not null && !inherit, lower, inherit, skipped);
    }
}
