using System.Collections.Concurrent;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using Wardrobe.Contracts.Engine;
using Wardrobe.Core.GameData;
using Wardrobe.Core.Library;

namespace Wardrobe.UI;

/// <summary>
/// Thumbnails for mods: the mod's own picture when it has one, otherwise the in-game icon of the first item, mount,
/// minion, accessory or emote it changes, otherwise a plain tile. Picture lists are looked up lazily (only for mods
/// that are drawn) and forgotten when the mod changes. Textures are loaded and released by Dalamud's shared texture
/// cache; nothing leaves the machine.
/// </summary>
public sealed class ModThumbnails : IDisposable
{
    private static readonly Vector4 Tile = new(0.16f, 0.16f, 0.18f, 1f);
    private static readonly Vector4 TileText = new(0.65f, 0.65f, 0.7f, 1f);

    private readonly IModEngine engine;
    private readonly ITextureProvider textures;
    private readonly CategoryIndex categories;
    private readonly GameDataHolder gameData;
    private readonly ConcurrentDictionary<ModId, Task<IReadOnlyList<string>>> images = new();

    public ModThumbnails(IModEngine engine, ITextureProvider textures, CategoryIndex categories, GameDataHolder gameData)
    {
        this.engine = engine;
        this.textures = textures;
        this.categories = categories;
        this.gameData = gameData;
        engine.Changed += OnChanged;
        engine.HealthChanged += OnHealthChanged;
    }

    /// <summary>The mod's own pictures if already known (starts the lookup otherwise).</summary>
    public IReadOnlyList<string> ImagesFor(ModId mod)
    {
        var task = images.GetOrAdd(mod, m => Task.Run(async () =>
        {
            var r = await engine.Mods.GetImagesAsync(m).ConfigureAwait(false);
            return r.IsSuccess ? r.Value! : (IReadOnlyList<string>)[];
        }));
        return task.IsCompletedSuccessfully ? task.Result : [];
    }

    /// <summary>The game icon id that stands for this mod, or 0.</summary>
    public uint IconFor(ModId mod)
    {
        if (gameData.Current is not { } index)
            return 0;
        foreach (var item in categories.AffectedFor(mod))
            if (index.IconFor(item.Kind, item.Id) is var icon and not 0)
                return icon;
        return 0;
    }

    public uint IconForItem(Contracts.GameData.GameEntityKind kind, uint id) => gameData.Current?.IconFor(kind, id) ?? 0;

    public IDalamudTextureWrap? GameIcon(uint iconId)
        => iconId == 0 ? null : textures.GetFromGameIcon(new GameIconLookup(iconId, false, true, null)).GetWrapOrDefault();

    public IDalamudTextureWrap? Picture(string path) => textures.GetFromFile(path).GetWrapOrDefault();

    /// <summary>Draws the best thumbnail for the mod into a square of <paramref name="size"/>. Returns what was shown.</summary>
    public ThumbnailKind Draw(ModId mod, float size, string placeholder)
    {
        var start = ImGui.GetCursorScreenPos();
        var box = new Vector2(size, size);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + box, ImGui.GetColorU32(Tile), 4f);

        var pictures = ImagesFor(mod);
        if (pictures.Count > 0 && Picture(pictures[0]) is { } pic)
        {
            DrawFitted(pic, start, box, cover: true);
            ImGui.Dummy(box);
            return ThumbnailKind.ModPicture;
        }

        if (GameIcon(IconFor(mod)) is { } icon)
        {
            var iconSize = Math.Min(size * 0.55f, icon.Width);
            var offset = (box - new Vector2(iconSize)) / 2f;
            draw.AddImage(icon.Handle, start + offset, start + offset + new Vector2(iconSize));
            ImGui.Dummy(box);
            return ThumbnailKind.GameIcon;
        }

        var text = placeholder.Length > 18 ? placeholder[..17] + "…" : placeholder;
        var textSize = ImGui.CalcTextSize(text);
        draw.AddText(start + (box - textSize) / 2f, ImGui.GetColorU32(TileText), text);
        ImGui.Dummy(box);
        return ThumbnailKind.Placeholder;
    }

    /// <summary>Draws a texture inside a box, keeping its aspect ratio (cover = crop to fill, else fit inside).</summary>
    public static void DrawFitted(IDalamudTextureWrap tex, Vector2 start, Vector2 box, bool cover)
    {
        var aspect = tex.Width / (float)Math.Max(1, tex.Height);
        var boxAspect = box.X / box.Y;
        var draw = ImGui.GetWindowDrawList();
        if (cover)
        {
            // Crop UVs so the picture fills the box.
            Vector2 uv0 = Vector2.Zero, uv1 = Vector2.One;
            if (aspect > boxAspect)
            {
                var visible = boxAspect / aspect;
                uv0.X = (1 - visible) / 2;
                uv1.X = 1 - uv0.X;
            }
            else
            {
                var visible = aspect / boxAspect;
                uv0.Y = (1 - visible) / 2;
                uv1.Y = 1 - uv0.Y;
            }

            draw.AddImageRounded(tex.Handle, start, start + box, uv0, uv1, 0xFFFFFFFF, 4f);
        }
        else
        {
            var size = aspect > boxAspect ? new Vector2(box.X, box.X / aspect) : new Vector2(box.Y * aspect, box.Y);
            var offset = (box - size) / 2f;
            draw.AddImage(tex.Handle, start + offset, start + offset + size);
        }
    }

    private void OnChanged(ModChange change)
    {
        if (change.Mod is { } mod && change.Kind is ModChangeKind.Added or ModChangeKind.Deleted or ModChangeKind.Moved or ModChangeKind.MetadataChanged)
            images.TryRemove(mod, out _);
        if (change.Kind is ModChangeKind.EngineStateChanged or ModChangeKind.LibraryMoved)
            images.Clear();
    }

    private void OnHealthChanged(EngineHealth health) => images.Clear(); // lookups fail while the engine is away

    public void Dispose()
    {
        engine.Changed -= OnChanged;
        engine.HealthChanged -= OnHealthChanged;
    }
}

public enum ThumbnailKind
{
    ModPicture,
    GameIcon,
    Placeholder,
}
