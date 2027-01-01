using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Library;
using Wardrobe.Core.Outfits;

namespace Wardrobe.UI;

/// <summary>
/// Import Glamourer Designs: search the user's Glamourer designs, see the mods each one links, wear one, or import it as an outfit.
/// An imported design stays a design-linked outfit (Glamourer applies the design itself), which is different from a complete
/// snapshot saved with "Save Current Look".
/// </summary>
public sealed class ImportDesignsWindow : Window
{
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);

    private readonly OutfitService outfits;
    private readonly IGlamourerBridge glamourer;
    private readonly ModLibraryService library;
    private readonly ModThumbnails thumbnails;

    private IReadOnlyList<GlamourerDesign> designs = [];
    private Guid? selected;
    private Task<(BridgeResult Result, IReadOnlyList<GlamourerDesignMod> Mods)>? designMods;
    private string filter = string.Empty;
    private string? message;
    private bool messageIsError;
    private volatile bool saving;

    /// <summary>The gallery shows the changes and wears the design (set by the Outfits tab).</summary>
    public Action<Outfit>? Wear { get; set; }

    /// <summary>Called with the new outfit's id after a design was imported.</summary>
    public Action<long>? Imported { get; set; }

    public ImportDesignsWindow(OutfitService outfits, IGlamourerBridge glamourer, ModLibraryService library, ModThumbnails thumbnails)
        : base("Import Glamourer Designs###WardrobeImportDesigns")
    {
        this.outfits = outfits;
        this.glamourer = glamourer;
        this.library = library;
        this.thumbnails = thumbnails;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(620, 380), MaximumSize = new Vector2(3000, 3000) };
        Size = new Vector2(760, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void Open()
    {
        message = null;
        IsOpen = true;
        BringToFront();
        _ = Reload();
    }

    private async Task Reload()
    {
        await glamourer.RefreshAsync().ConfigureAwait(false);
        designs = await glamourer.GetDesignsAsync().ConfigureAwait(false);
        if (selected is { } id)
            designMods = glamourer.GetDesignModsAsync(id); // it may have been edited in Glamourer since
    }

    public override void Draw()
    {
        var scale = ImGuiHelpers.GlobalScale;
        if (!glamourer.IsAvailable)
        {
            ImGui.TextColored(Bad, $"Glamourer: {glamourer.Status}");
            if (ImGui.Button("Check again"))
                _ = Reload();
            return;
        }

        ImGui.TextColored(Dim, "Importing keeps the design linked: wearing the outfit applies the Glamourer design and switches on the mods it links. "
                               + "To keep a complete look with your exact mods, priorities and dyes instead, use Save Current Look.");
        if (message is { } m)
            ImGui.TextColored(messageIsError ? Bad : Good, m);

        var height = ImGui.GetContentRegionAvail().Y;
        if (ImGui.BeginChild("##designlist", new Vector2(280 * scale, height), true))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##designfilter", $"Search {designs.Count} designs", ref filter, 100);
            foreach (var d in designs)
            {
                var label = d.Path ?? d.Name;
                if (filter.Length > 0 && !label.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                var saved = outfits.SavedFor(d.Id) is not null;
                if (ImGui.Selectable($"{label}{(saved ? "  (imported)" : "")}##d{d.Id}", selected == d.Id))
                {
                    selected = d.Id;
                    designMods = glamourer.GetDesignModsAsync(d.Id);
                }
            }
        }

        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##designdetail", new Vector2(0, height), true))
        {
            if (selected is { } id && designs.FirstOrDefault(d => d.Id == id) is { } design)
                DrawDesign(design);
            else
                ImGui.TextColored(Dim, "Pick a design on the left.");
        }

        ImGui.EndChild();
    }

    private void DrawDesign(GlamourerDesign d)
    {
        ImGui.TextUnformatted(d.Name);
        if (d.Path is { } path && path != d.Name)
            ImGui.TextColored(Dim, path);
        if (designMods is not { IsCompleted: true } task)
        {
            ImGui.TextColored(Dim, "Reading the design…");
            return;
        }

        var (result, mods) = task.IsCompletedSuccessfully ? task.Result : (BridgeResult.Fail(task.Exception?.GetBaseException().Message ?? "Failed."), []);
        if (!result.Ok)
        {
            ImGui.TextColored(Bad, result.Error ?? "Could not read the design.");
            return;
        }

        var outfit = outfits.FromDesign(d, mods);
        var off = mods.Count(m => !m.Enabled);
        ImGui.TextColored(Dim, $"Links {outfit.Mods.Count} mod(s) it switches on{(off > 0 ? $" ({off} it switches off are not used)" : "")}.");
        if (outfits.SavedFor(d.Id) is { } saved)
            ImGui.TextColored(Dim, $"Already imported as \"{saved.Name}\".");

        var canWear = outfits.CanApply && !outfits.IsBusy && Wear is not null;
        if (!canWear)
            ImGui.BeginDisabled();
        if (ImGui.Button("Wear This"))
            Wear!(outfit);
        if (!canWear)
            ImGui.EndDisabled();
        ImGui.SameLine();
        var importing = saving; // read once: the click changes it
        if (importing)
            ImGui.BeginDisabled();
        if (ImGui.Button("Import as outfit"))
        {
            saving = true;
            outfits.SaveOutfitAsync(outfit).ContinueWith(t =>
            {
                saving = false;
                if (t.IsCompletedSuccessfully)
                {
                    message = $"Imported \"{d.Name}\". It is in the gallery now; add a screenshot from its card.";
                    messageIsError = false;
                    Imported?.Invoke(t.Result);
                }
                else
                {
                    message = t.Exception?.GetBaseException().Message ?? "Import failed.";
                    messageIsError = true;
                }
            }, TaskScheduler.Default);
        }

        if (importing)
            ImGui.EndDisabled();

        ImGui.Separator();
        var rows = library.Snapshot.Mods.ToDictionary(r => r.Id);
        if (mods.Count == 0)
            ImGui.TextColored(Dim, "This design links no mods; wearing it only changes the Glamourer look.");
        foreach (var m in mods)
        {
            ImGui.PushID(m.Mod.Directory);
            thumbnails.Draw(m.Mod, 40f, string.Empty);
            ImGui.SameLine();
            ImGui.BeginGroup();
            ImGui.TextColored(m.Enabled ? new Vector4(1, 1, 1, 1) : Dim, m.Enabled ? m.Name : $"{m.Name} (the design switches it off: not used)");
            if (!rows.TryGetValue(m.Mod, out var row))
                ImGui.TextColored(Bad, "Not installed (will be skipped)");
            else
                ImGui.TextColored(row.Enabled ? Good : Dim, row.Enabled ? "on now" : "off now");
            ImGui.EndGroup();
            ImGui.PopID();
        }
    }
}
