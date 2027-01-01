using System.Numerics;
using Dalamud.Bindings.ImGui;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Priority;
using Wardrobe.Core.Library;
using Wardrobe.Core.Priority;

namespace Wardrobe.UI;

/// <summary>
/// Conflict dashboard for the local player's collection: every pair of enabled mods that change the same files, who wins,
/// ties, mods that are fully covered, protected mods that lose files, and a suggestion per pair. Actions go through
/// Smart Priority ("Make … win", with its usual preview) or ask before disabling. Nothing changes from just looking.
/// </summary>
public sealed class ConflictsTab
{
    private const string DisablePopup = "Disable mod###wardrobeConflictDisable";
    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);

    private enum Filter { All, Ties, Hidden, Protected, BodySkin }
    private static readonly string[] FilterLabels = ["All conflicts", "Same priority (undecided)", "Mods that change nothing", "Protected mods losing files", "Body/skin/shared files"];

    private readonly SmartPriorityService service;
    private readonly SmartPriorityUi priority;
    private readonly ModLibraryService library;
    private readonly ModThumbnails thumbnails;

    private Task<(ConflictReport? Report, string? Error)>? building;
    private ConflictReport? report;
    private string? error;
    private volatile bool stale = true;
    private DateTimeOffset lastBuild = DateTimeOffset.MinValue;
    private int filter;
    private string search = string.Empty;
    private ConflictPair? selected;
    private Task<ModId?>? actual;
    private (ModId Mod, string Name)? pendingDisable;
    private string? message;

    private readonly PanelLayout panels;

    private readonly PenumbraLinks penumbra;

    public ConflictsTab(SmartPriorityService service, SmartPriorityUi priority, ModLibraryService library, ModThumbnails thumbnails, PanelLayout panels, PenumbraLinks penumbra)
    {
        this.panels = panels;
        this.penumbra = penumbra;
        this.service = service;
        this.priority = priority;
        this.library = library;
        this.thumbnails = thumbnails;
        service.Changed += () => stale = true;
        library.Updated += _ => stale = true;
    }

    public void Draw()
    {
        if (building is { IsCompleted: true } b)
        {
            building = null;
            (report, error) = b.IsFaulted ? (null, b.Exception?.GetBaseException().Message) : b.Result;
            lastBuild = DateTimeOffset.Now;
            actual = null; // it was about the earlier settings
            if (selected is { } s && report is not null)
                selected = report.Pairs.FirstOrDefault(p => p.A == s.A && p.B == s.B);
        }

        // Rebuild when settings changed (Smart Priority, toggles, Penumbra edits), at most every 2 seconds.
        if (stale && building is null && DateTimeOffset.Now - lastBuild > TimeSpan.FromSeconds(2))
        {
            stale = false;
            building = service.AnalyzeCollectionAsync();
        }

        DrawHeader();
        ImGui.Separator();
        if (report is null)
        {
            ImGui.TextColored(error is null ? Dim : Bad, error ?? "Analysing your collection…");
            return;
        }

        var avail = ImGui.GetContentRegionAvail();
        panels.Left("conflicts", 420f, avail.Y, size => DrawList(report, size));
        if (ImGui.BeginChild("##conflictdetail", new Vector2(0, avail.Y), true))
        {
            if (selected is { } p)
                DrawPair(report, p);
            else
                ImGui.TextWrapped("Pick a conflict on the left. A conflict means two enabled mods change some of the same game files; the one with the "
                                  + "higher priority shows. \"Make … win\" uses Smart Priority (you see the change first); nothing changes from looking.");
        }

        ImGui.EndChild();
        DrawDisablePopup();
    }

    private void DrawHeader()
    {
        if (ImGui.Button(building is null ? "Refresh" : "Analysing…") && building is null)
            stale = true;
        ImGui.SameLine();
        if (report is { } r)
        {
            ImGui.TextColored(Dim, $"{r.Collection.Name} · {r.Pairs.Count} conflicting pairs · {r.Ties.Count()} undecided · "
                                   + $"{r.FullyHidden.Count()} mods change nothing · {r.ProtectedOverridden.Count()} protected losing files");
            if (r.NotAnalysed.Count > 0)
            {
                ImGui.TextColored(Warn, $"{r.NotAnalysed.Count} enabled mod(s) are not analysed yet and are not counted (rescan in Diagnostics).");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(string.Join("\n", r.NotAnalysed.Take(30)));
            }
        }

        ImGui.SetNextItemWidth(260);
        ImGui.Combo("##conflictfilter", ref filter, FilterLabels, FilterLabels.Length);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(260);
        ImGui.InputTextWithHint("##conflictsearch", "Find a mod", ref search, 100);
        ImGui.SameLine();
        ImGui.TextColored(Dim, "Metadata changes (Eqp, Imc…) are not compared yet.");
        if (message is not null)
            ImGui.TextColored(Dim, message);
    }

    private IReadOnlyList<ConflictPair> Visible(ConflictReport r)
    {
        var hidden = r.FullyHidden.Select(m => m.Mod).ToHashSet();
        IEnumerable<ConflictPair> q = (Filter)filter switch
        {
            Filter.Ties => r.Ties,
            Filter.Hidden => r.Pairs.Where(p => p.LoserId is { } l && hidden.Contains(l)),
            Filter.Protected => r.ProtectedOverridden,
            Filter.BodySkin => r.Pairs.Where(p => p.SharedDependencyCount > 0),
            _ => r.Pairs,
        };
        if (search.Length > 0)
            q = q.Where(p => p.NameA.Contains(search, StringComparison.OrdinalIgnoreCase) || p.NameB.Contains(search, StringComparison.OrdinalIgnoreCase));
        return q.ToList();
    }

    private void DrawList(ConflictReport r, Vector2 size)
    {
        if (!ImGui.BeginChild("##conflictlist", size, true))
        {
            ImGui.EndChild();
            return;
        }

        var rows = Visible(r);
        if (rows.Count == 0)
            ImGui.TextColored(Good, r.Pairs.Count == 0 ? "No enabled mods change the same files." : "Nothing matches this filter.");

        // Manual virtualisation: fixed row height, only visible rows are drawn.
        var rowH = ImGui.GetTextLineHeightWithSpacing() * 2;
        var first = Math.Max(0, (int)(ImGui.GetScrollY() / rowH) - 1);
        var count = (int)(size.Y / rowH) + 3;
        ImGui.SetCursorPosY(first * rowH + ImGui.GetStyle().WindowPadding.Y);
        for (var i = first; i < Math.Min(rows.Count, first + count); i++)
        {
            var p = rows[i];
            ImGui.PushID(i);
            var title = p.Winner == PairWinner.Tie ? $"{p.NameA}  =  {p.NameB}" : $"{p.WinnerName}  >  {p.LoserName}";
            if (ImGui.Selectable($"{title}##row", selected is { } s && s.A == p.A && s.B == p.B, ImGuiSelectableFlags.None, new Vector2(0, rowH - 2)))
            {
                selected = p;
                actual = null;
            }

            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - ImGui.GetTextLineHeightWithSpacing());
            var (note, colour) = p.Winner == PairWinner.Tie ? ("same priority: Penumbra decides", Warn)
                : p.LoserProtections.Count > 0 ? ("protected mod loses", Bad)
                : p.Identical ? ("identical files", Dim)
                : p.SharedDependencyCount > 0 ? ("includes body/skin files", Warn)
                : ("wins by priority", Dim);
            ImGui.TextColored(colour, $"    {p.SharedCount} file(s) · {note}");
            ImGui.PopID();
        }

        ImGui.SetCursorPosY(rows.Count * rowH + ImGui.GetStyle().WindowPadding.Y);
        ImGui.Dummy(new Vector2(1, 1));
        ImGui.EndChild();
    }

    private void DrawPair(ConflictReport r, ConflictPair p)
    {
        var sa = r.Mods.FirstOrDefault(m => m.Mod == p.A);
        var sb = r.Mods.FirstOrDefault(m => m.Mod == p.B);
        DrawSide(p.A, p.NameA, p.PriorityA, sa, p.Winner == PairWinner.A, p.ProtectionsA);
        DrawSide(p.B, p.NameB, p.PriorityB, sb, p.Winner == PairWinner.B, p.ProtectionsB);

        ImGui.Separator();
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(p.Winner == PairWinner.Tie || p.LoserProtections.Count > 0 ? Warn : Dim, r.Recommend(p));
        ImGui.PopTextWrapPos();
        ImGui.TextColored(Dim, $"{p.SharedCount} shared file(s): " + string.Join(", ", p.SharedKinds.OrderByDescending(k => k.Value).Select(k => $"{k.Value} {k.Key.ToString().ToLowerInvariant()}")));

        var busy = priority.IsBusy; // read once per frame
        if (busy)
            ImGui.BeginDisabled();
        if (ImGui.Button($"Make \"{Short(p.NameA)}\" win##winA"))
            priority.MakeWin(p.A);
        ImGui.SameLine();
        if (ImGui.Button($"Make \"{Short(p.NameB)}\" win##winB"))
            priority.MakeWin(p.B);
        if (busy)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Smart Priority: the smallest priority that beats every enabled mod it conflicts with. You see the change first if it has side effects; it can be undone in the Priority tab.");

        if (ImGui.Button($"Disable \"{Short(p.NameA)}\"…##offA"))
            pendingDisable = (p.A, p.NameA);
        ImGui.SameLine();
        if (ImGui.Button($"Disable \"{Short(p.NameB)}\"…##offB"))
            pendingDisable = (p.B, p.NameB);
        ImGui.SameLine();
        if (ImGui.Button("Ask Penumbra who shows"))
            actual = service.ActualWinnerAsync(p);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Resolves a few shared files through Penumbra to see which mod they really come from (useful for ties).");
        if (actual is { IsCompleted: true } a)
            ImGui.TextColored(Dim, a.IsCompletedSuccessfully && a.Result is { } w
                ? $"Penumbra: the shared files come from \"{(w == p.A ? p.NameA : p.NameB)}\"."
                : "Penumbra could not tell (path resolution unavailable, or the shared files are swaps).");

        ImGui.Separator();
        ImGui.TextColored(Dim, p.SharedCount > p.SharedPaths.Count ? $"Shared files (first {p.SharedPaths.Count}):" : "Shared files:");
        if (ImGui.BeginChild("##sharedpaths", new Vector2(0, ImGui.GetContentRegionAvail().Y), false))
            foreach (var path in p.SharedPaths)
                ImGui.TextColored(ActiveResources.IsSharedDependency(path) ? Warn : Dim, path);
        ImGui.EndChild();
    }

    private void DrawSide(ModId id, string name, int prio, ModConflictSummary? s, bool winner, IReadOnlyList<ProtectionKind> protections)
    {
        ImGui.PushID(id.Directory);
        thumbnails.Draw(id, 48f, string.Empty);
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.TextColored(winner ? Good : new Vector4(1, 1, 1, 1), name + (winner ? "  (wins)" : ""));
        ImGui.TextColored(Dim, $"priority {prio}{(protections.Count > 0 ? $" · {string.Join(", ", protections)}" : "")}");
        if (s is not null)
            ImGui.TextColored(s.State == ModConflictState.FullyHidden ? Bad : Dim,
                $"{s.ActivePaths} file(s): wins {s.Won}, loses {s.Lost}, undecided {s.Tied}" + (s.State == ModConflictState.FullyHidden ? " — changes nothing now" : ""));
        penumbra.Button(id, name, small: true, id: $"conflict_{id.Directory}");
        ImGui.EndGroup();
        ImGui.PopID();
    }

    private void DrawDisablePopup()
    {
        if (pendingDisable is not null && !ImGui.IsPopupOpen(DisablePopup))
            ImGui.OpenPopup(DisablePopup);
        if (!ImGui.BeginPopupModal(DisablePopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        if (pendingDisable is not { } d)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        ImGui.TextUnformatted($"Turn \"{d.Name}\" off in {library.Snapshot.Collection?.Name}?");
        ImGui.TextColored(Dim, "Only this collection. You can turn it back on any time; nothing is deleted.");
        if (ImGui.Button("Turn off"))
        {
            var mod = d.Mod;
            _ = library.SetEnabledAsync(mod, false).ContinueWith(t =>
            {
                message = t.IsCompletedSuccessfully && t.Result.IsSuccess ? $"Turned off {d.Name}."
                    : $"Could not turn off {d.Name}: {(t.IsCompletedSuccessfully ? t.Result.Message ?? t.Result.Status.ToString() : t.Exception?.GetBaseException().Message)}";
                stale = true;
            }, TaskScheduler.Default);
            pendingDisable = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            pendingDisable = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private static string Short(string name) => name.Length <= 28 ? name : name[..26] + "…";
}
