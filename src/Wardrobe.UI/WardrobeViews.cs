using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Utility;
using Wardrobe.Contracts.Engine;
using Wardrobe.Core.Classification;
using Wardrobe.Core.Library;

namespace Wardrobe.UI;

/// <summary>Favourites are a user tag, so they survive rescans, show in search and live with the other corrections.</summary>
public static class Favourites
{
    public const string Tag = "favourite";
    public static readonly Vector4 Gold = new(1f, 0.82f, 0.25f, 1f);

    public static bool Is(CategoryIndex index, ModId mod) => index.TagsFor(mod).Any(t => t.Tag == Tag);

    public static void DrawStar(CategoryIndex index, ModCorrections corrections, ModId mod)
    {
        var fav = Is(index, mod);
        ImGui.PushID($"fav_{mod.Directory}");
        var grey = new Vector4(0.45f, 0.45f, 0.45f, 1f);
        ImGui.PushStyleColor(ImGuiCol.Text, fav ? Gold : grey);
        var clicked = ImGuiComponents.IconButton(0, FontAwesomeIcon.Star, new Vector4(0, 0, 0, 0), null, null, null);
        ImGui.PopStyleColor();
        ImGui.PopID();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(fav ? "Remove from favourites" : "Add to favourites");
        if (clicked && !IsRepeatClick())
            _ = corrections.SetTagAsync(mod, Tag, !fav);
    }

    /// <summary>
    /// The second press of a double-click. The first one moves the card, so the second would hit the star of the card now in its place.
    /// </summary>
    public static bool IsRepeatClick()
        => (ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsMouseReleased(ImGuiMouseButton.Left)) && ImGui.GetIO().MouseClickedLastCount[0] > 1;
}

/// <summary>
/// Thumbnail grid of mods. Only the visible rows are drawn, so 400+ mods scroll smoothly and only visible mods
/// load pictures.
/// </summary>
public sealed class ModGridView(ModThumbnails thumbnails, CategoryIndex categories, ModCorrections corrections, PenumbraLinks penumbra)
{
    private static readonly Vector4 Selected = new(0.95f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);

    public float TileSize = 140f;

    public void Draw(IReadOnlyList<ModRow> rows, ref ModId? selected, bool canToggle, Action<ModId, bool> toggle, Action<ModId, string> openEditor, Vector2 size)
    {
        if (!ImGui.BeginChild("##grid", size, false))
        {
            ImGui.EndChild();
            return;
        }

        var style = ImGui.GetStyle();
        var tile = TileSize;
        var cellW = tile + style.ItemSpacing.X;
        var lineH = ImGui.GetTextLineHeight();
        var cellH = tile + lineH * 2 + ImGui.GetFrameHeight() + style.ItemSpacing.Y * 3 + 6;
        var columns = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + style.ItemSpacing.X) / cellW));
        var totalRows = (rows.Count + columns - 1) / columns;

        // Manual virtualisation: skip rows above and below the visible area.
        var first = Math.Max(0, (int)(ImGui.GetScrollY() / cellH) - 1);
        var visible = (int)(ImGui.GetWindowHeight() / cellH) + 3;
        var last = Math.Min(totalRows, first + visible);
        var origin = ImGui.GetCursorPos();

        for (var r = first; r < last; r++)
        {
            for (var c = 0; c < columns; c++)
            {
                var i = r * columns + c;
                if (i >= rows.Count)
                    break;
                ImGui.SetCursorPos(origin + new Vector2(c * cellW, r * cellH));
                DrawTile(rows[i], ref selected, canToggle, toggle, openEditor, tile);
            }
        }

        ImGui.SetCursorPos(origin + new Vector2(0, totalRows * cellH));
        ImGui.Dummy(new Vector2(1, 1));
        if (rows.Count == 0)
            ImGui.TextColored(Dim, "No mods match.");
        ImGui.EndChild();
    }

    private void DrawTile(ModRow row, ref ModId? selected, bool canToggle, Action<ModId, bool> toggle, Action<ModId, string> openEditor, float tile)
    {
        ImGui.PushID(row.Id.Directory);
        ImGui.BeginGroup();
        var start = ImGui.GetCursorScreenPos();
        var primary = categories.MostSpecificPrimary(row.Id).Select(c => categories.NameOf(c.CategoryKey)).FirstOrDefault() ?? "";
        thumbnails.Draw(row.Id, tile, primary);

        // The picture is the click target: select; double-click opens the category editor.
        ImGui.SetCursorScreenPos(start);
        if (ImGui.InvisibleButton("##pick", new Vector2(tile, tile)))
            selected = row.Id;
        if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            openEditor(row.Id, row.Name);
        if (ImGui.IsItemHovered() && !ImGui.IsPopupOpen("##tilectx"))
            ImGui.SetTooltip($"{row.Name}\n{string.Join(", ", categories.MostSpecificPrimary(row.Id).Select(c => categories.NameOf(c.CategoryKey)))}\nRight-click for more.");
        if (ImGui.BeginPopupContextItem("##tilectx"))
        {
            penumbra.MenuItem(row.Id, row.Name);
            if (ImGui.MenuItem("Edit categories & tags…"))
                openEditor(row.Id, row.Name);
            ImGui.EndPopup();
        }

        if (selected == row.Id)
            ImGui.GetWindowDrawList().AddRect(start - new Vector2(2), start + new Vector2(tile + 2), ImGui.GetColorU32(Selected), 5f, ImDrawFlags.None, 2f);

        // Name: up to two lines, clipped to the tile width.
        var nameStart = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        ImGui.PushClipRect(nameStart, nameStart + new Vector2(tile, lineH * 2), true);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + tile);
        ImGui.TextUnformatted(row.Name);
        ImGui.PopTextWrapPos();
        ImGui.PopClipRect();
        ImGui.SetCursorScreenPos(nameStart + new Vector2(0, lineH * 2 + 2));

        var enabled = row.Enabled;
        if (!canToggle)
            ImGui.BeginDisabled();
        if (ImGui.Checkbox("##on", ref enabled))
            toggle(row.Id, enabled);
        if (!canToggle)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(row.Enabled ? "Enabled in this collection" : "Disabled in this collection");
        ImGui.SameLine();
        Favourites.DrawStar(categories, corrections, row.Id);

        ImGui.EndGroup();
        ImGui.PopID();
    }
}

/// <summary>Details of the selected mod: its pictures, text, categories, tags and what it changes in game.</summary>
public sealed class ModInspector(IModEngine engine, ModThumbnails thumbnails, CategoryIndex categories, ModCorrections corrections, CorrectionWindow correctionWindow, SmartPriorityUi priority, ReassignmentWindow reassign,
    PenumbraLinks penumbra, ModOptionsUi options)
{
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 User = new(0.55f, 0.75f, 1f, 1f);

    private ModId? loadedFor;
    private Task<EngineResult<ModMetadata>>? metadata;
    private int pictureIndex;
    private float wearControlsHeight;

    /// <summary>
    /// The selected mod: name and on/off switch always visible, everything else in tabs so each fits without scrolling in a normal window.
    /// The chosen tab stays open when another mod is selected.
    /// </summary>
    /// <returns>False when the user closed the inspector.</returns>
    public bool Draw(ModRow row, bool canToggle, Action<ModId, bool> toggle, Vector2 size)
    {
        if (loadedFor != row.Id)
        {
            loadedFor = row.Id;
            pictureIndex = 0;
            metadata = engine.Mods.GetMetadataAsync(row.Id);
        }

        var open = true;
        if (!ImGui.BeginChild("##inspector", size, true))
        {
            ImGui.EndChild();
            return open;
        }

        if (ImGuiComponents.IconButton(1, FontAwesomeIcon.Times))
            open = false;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Close");

        var meta = metadata is { IsCompletedSuccessfully: true } t && t.Result.IsSuccess ? t.Result.Value : null;
        DrawHeader(row, meta, canToggle, toggle);

        if (ImGui.BeginTabBar("##inspectorTabs"))
        {
            DrawTab("Wear###wear", () => DrawWearTab(row));
            DrawTab(options.TabLabel(row.Id), () => options.Draw(row));
            DrawTab("Details###details", () => DrawDetailsTab(row, meta));
            ImGui.EndTabBar();
        }

        ImGui.EndChild();
        return open;
    }

    /// <summary>One tab with its own scroll area, so the header and the tabs stay in place when a long tab does scroll.</summary>
    private static void DrawTab(string label, Action content)
    {
        if (!ImGui.BeginTabItem(label))
            return;
        if (ImGui.BeginChild("##content", ImGui.GetContentRegionAvail(), false))
            content();
        ImGui.EndChild();
        ImGui.EndTabItem();
    }

    private void DrawHeader(ModRow row, ModMetadata? meta, bool canToggle, Action<ModId, bool> toggle)
    {
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(row.Name);
        if (meta is not null && (meta.Author is not null || meta.Version is not null))
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Dim);
            ImGui.TextUnformatted($"by {meta.Author ?? "?"}{(meta.Version is { Length: > 0 } v ? $" · v{v}" : "")}");
            ImGui.PopStyleColor();
        }

        ImGui.PopTextWrapPos();

        var enabled = row.Enabled;
        if (!canToggle)
            ImGui.BeginDisabled();
        if (ImGui.Checkbox("Enabled", ref enabled))
            toggle(row.Id, enabled);
        if (!canToggle)
            ImGui.EndDisabled();
        ImGui.SameLine();
        Favourites.DrawStar(categories, corrections, row.Id);
    }

    /// <summary>The picture takes the height the wear buttons leave free (their height is measured on the frame before).</summary>
    private void DrawWearTab(ModRow row)
    {
        var avail = ImGui.GetContentRegionAvail();
        var free = avail.Y - wearControlsHeight - ImGui.GetStyle().ItemSpacing.Y;
        var tallest = Math.Min(avail.X * 0.75f, 260f * ImGuiHelpers.GlobalScale);
        DrawPictures(row, avail.X, Math.Clamp(free, Math.Min(80f * ImGuiHelpers.GlobalScale, tallest), tallest));

        var top = ImGui.GetCursorPosY();
        priority.DrawWearSection(row);
        wearControlsHeight = ImGui.GetCursorPosY() - top;
    }

    private void DrawDetailsTab(ModRow row, ModMetadata? meta)
    {
        var affected = categories.AffectedFor(row.Id);
        if (ImGui.SmallButton("Edit categories & tags"))
            correctionWindow.Open(row.Id, row.Name);
        SameLineIfFits($"Open in {penumbra.Navigation.EngineName}");
        penumbra.Button(row.Id, row.Name, small: true, id: "inspector");
        if (affected.Any(a => Contracts.Equipment.ModelKey.Parse(a.Via) is not null))
        {
            SameLineIfFits("Change item...");
            if (ImGui.SmallButton("Change item..."))
                reassign.Open(row.Id, row.Name);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Show this mod on another item in the same slot: preview, apply to your collection, or save as a new mod.");
        }

        if (meta?.Website is { Length: > 0 } site && Uri.TryCreate(site, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            SameLineIfFits("Open website");
            if (ImGui.SmallButton("Open website"))
                Util.OpenLink(uri.ToString());
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(uri.ToString());
        }

        penumbra.DrawLastProblem();

        ImGui.Separator();
        var cats = categories.MostSpecificPrimary(row.Id);
        ImGui.TextWrapped("Categories: " + (cats.Count == 0 ? "—" : string.Join(", ", cats.Select(c => categories.NameOf(c.CategoryKey)))));
        var tags = categories.TagsFor(row.Id).Where(t => t.Tag != Favourites.Tag).ToList();
        if (tags.Count > 0)
        {
            ImGui.TextUnformatted("Tags:");
            foreach (var tag in tags)
            {
                SameLineIfFits(tag.Tag);
                ImGui.TextColored(tag.Stage == EffectiveClassification.UserStage ? User : Dim, tag.Tag);
            }
        }

        ImGui.Separator();
        priority.DrawPrioritySection(row);

        // Long parts fold away. The IDs are the same for every mod, so what you open stays open.
        if (affected.Count > 0 && ImGui.CollapsingHeader($"Changes in game ({affected.Count})###affected"))
            DrawAffected(affected);
        if (meta?.Description is { Length: > 0 } description && ImGui.CollapsingHeader("Description###description"))
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextUnformatted(description.Length > 4000 ? description[..4000] + "…" : description);
            ImGui.PopTextWrapPos();
        }
    }

    /// <summary>Continues the row only when a small button with this label still fits; otherwise starts a new line.</summary>
    internal static void SameLineIfFits(string label)
    {
        var style = ImGui.GetStyle();
        var width = ImGui.CalcTextSize(label).X + style.FramePadding.X * 2;
        var right = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        if (ImGui.GetItemRectMax().X + style.ItemSpacing.X + width <= right)
            ImGui.SameLine();
    }

    private void DrawPictures(ModRow row, float width, float height)
    {
        var pictures = thumbnails.ImagesFor(row.Id);
        // The row for switching pictures is part of the height.
        var box = new Vector2(width, pictures.Count > 1 ? height - ImGui.GetFrameHeightWithSpacing() : height);
        var start = ImGui.GetCursorScreenPos();
        if (pictures.Count > 0)
        {
            pictureIndex = Math.Clamp(pictureIndex, 0, pictures.Count - 1);
            if (thumbnails.Picture(pictures[pictureIndex]) is { } pic)
                ModThumbnails.DrawFitted(pic, start, box, cover: false);
            ImGui.Dummy(box);
            if (pictures.Count > 1)
            {
                if (ImGui.ArrowButton("##previousPicture", ImGuiDir.Left))
                    pictureIndex = (pictureIndex + pictures.Count - 1) % pictures.Count;
                ImGui.SameLine();
                if (ImGui.ArrowButton("##nextPicture", ImGuiDir.Right))
                    pictureIndex = (pictureIndex + 1) % pictures.Count;
                ImGui.SameLine();
                ImGui.TextColored(Dim, $"{pictureIndex + 1} / {pictures.Count}");
            }
        }
        else if (thumbnails.GameIcon(thumbnails.IconFor(row.Id)) is { } icon)
        {
            var s = Math.Min(96f, icon.Width);
            ImGui.SetCursorScreenPos(start + new Vector2((width - s) / 2, 4));
            ImGui.Image(icon.Handle, new Vector2(s));
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Dim, "No picture in this mod; showing the game icon of what it changes.");
            ImGui.PopTextWrapPos();
        }
        else
        {
            ImGui.TextColored(Dim, "No picture in this mod.");
        }
    }

    private void DrawAffected(IReadOnlyList<Contracts.Library.AffectedItem> affected)
    {
        const float icon = 24f;
        foreach (var item in affected.Take(40))
        {
            if (thumbnails.GameIcon(IconOf(item)) is { } tex)
                ImGui.Image(tex.Handle, new Vector2(icon));
            else
                ImGui.Dummy(new Vector2(icon));
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(item.Name);
        }

        if (affected.Count > 40)
            ImGui.TextColored(Dim, $"… {affected.Count - 40} more");
    }

    private uint IconOf(Contracts.Library.AffectedItem item) => thumbnails.IconForItem(item.Kind, item.Id);
}
