using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Studio;

namespace Wardrobe.UI;

/// <summary>
/// Draws a Wardrobe Studio card picture with ImGui: the background (solid, gradients, image, vignette), a soft ground shadow and the
/// transparent character placed by <see cref="StudioLayout"/>. Everything is composited while drawing — no new picture is made, so a change
/// of preset shows at once and never touches the saved screenshot. Shadow and lighting are display effects only.
/// </summary>
public static class StudioPainter
{
    /// <summary>Draws the whole card picture inside min..min+box (clipped).</summary>
    public static StudioPlacement Draw(ImDrawListPtr draw, IDalamudTextureWrap character, CharacterBox? box, Vector2 min, Vector2 size,
        StudioPreset preset, StudioChoice? choice, float referenceHeight, float rounding, IDalamudTextureWrap? backgroundImage = null)
    {
        var max = min + size;
        draw.PushClipRect(min, max, true);
        Background(draw, min, size, preset.Background, rounding, backgroundImage);
        var placement = StudioLayout.Place(new Vector2(character.Width, character.Height), box, size, preset, choice, referenceHeight);
        if ((choice?.Shadow ?? preset.Shadow.Enabled) && placement.Framed)
            Shadow(draw, min, placement, preset.Shadow);
        draw.AddImage(character.Handle, min + placement.Min, min + placement.Max);
        if (preset.Border)
            draw.AddRect(min + new Vector2(3), max - new Vector2(3), Colour(0xFFFFFFFF, 0.35f), rounding, ImDrawFlags.None, 1.5f);
        draw.PopClipRect();
        return placement;
    }

    public static void Background(ImDrawListPtr draw, Vector2 min, Vector2 size, StudioBackground bg, float rounding, IDalamudTextureWrap? image = null)
    {
        var max = min + size;
        var a = Shade(bg.ColorA, bg.Brightness, bg.Opacity);
        var b = Shade(bg.ColorB, bg.Brightness, bg.Opacity);
        switch (bg.Kind)
        {
            case StudioBackgroundKind.Solid:
                draw.AddRectFilled(min, max, a, rounding, ImDrawFlags.RoundCornersTop);
                break;
            case StudioBackgroundKind.Linear:
                draw.AddRectFilledMultiColor(min, max, a, a, b, b);
                break;
            case StudioBackgroundKind.Radial:
            {
                draw.AddRectFilled(min, max, b, rounding, ImDrawFlags.RoundCornersTop);
                var center = min + new Vector2(size.X * 0.5f, size.Y * 0.42f);
                var outer = size.Length() * 0.55f;
                const int steps = 28;
                for (var i = 0; i < steps; i++)
                {
                    var t = (i + 1) / (float)steps; // 0 → edge colour, 1 → centre colour
                    draw.AddCircleFilled(center, outer * (1 - t * 0.92f), Lerp(b, a, t * t), 48);
                }

                break;
            }
            case StudioBackgroundKind.Image when image is not null:
            {
                var (uv0, uv1) = GalleryLayout.Fill(image.Width, image.Height, size);
                draw.AddImage(image.Handle, min, max, uv0, uv1, Colour(0xFFFFFFFF, bg.Opacity) & Brightness(bg.Brightness));
                break;
            }
        }

        if (bg.Vignette > 0 && bg.Kind != StudioBackgroundKind.Transparent)
        {
            var edge = Colour(0xFF000000, Math.Clamp(bg.Vignette, 0, 1) * bg.Opacity);
            const uint clear = 0x00000000;
            var band = size * 0.22f;
            draw.AddRectFilledMultiColor(min, new Vector2(max.X, min.Y + band.Y), edge, edge, clear, clear);
            draw.AddRectFilledMultiColor(new Vector2(min.X, max.Y - band.Y), max, clear, clear, edge, edge);
            draw.AddRectFilledMultiColor(min, new Vector2(min.X + band.X, max.Y), edge, clear, clear, edge);
            draw.AddRectFilledMultiColor(new Vector2(max.X - band.X, min.Y), max, clear, edge, edge, clear);
        }
    }

    // Soft shadow: stacked ellipses, faint and wide outside, darker in the middle.
    private static void Shadow(ImDrawListPtr draw, Vector2 min, StudioPlacement p, StudioShadow s)
    {
        var (center, width) = p.Ground;
        center += min;
        var rx = MathF.Max(6f, width * 0.6f);
        var ry = rx * 0.14f;
        var layers = 6;
        var spread = 1f + Math.Clamp(s.Softness, 0f, 1f) * 0.8f;
        for (var i = 0; i < layers; i++)
        {
            var t = i / (float)(layers - 1); // 0 outer → 1 inner
            var k = spread - (spread - 0.45f) * t;
            Ellipse(draw, center, rx * k, ry * k, Colour(0xFF000000, s.Opacity / layers * 1.6f));
        }
    }

    private static void Ellipse(ImDrawListPtr draw, Vector2 c, float rx, float ry, uint colour)
    {
        const int segments = 40;
        for (var i = 0; i < segments; i++)
        {
            var a = MathF.Tau * i / segments;
            draw.PathLineTo(c + new Vector2(MathF.Cos(a) * rx, MathF.Sin(a) * ry));
        }

        draw.PathFillConvex(colour);
    }

    /// <summary>A packed colour (0xAABBGGRR) with brightness and opacity applied.</summary>
    public static uint Shade(uint abgr, float brightness, float opacity)
    {
        var r = (byte)Math.Clamp((abgr & 0xFF) * brightness, 0, 255);
        var g = (byte)Math.Clamp(((abgr >> 8) & 0xFF) * brightness, 0, 255);
        var b = (byte)Math.Clamp(((abgr >> 16) & 0xFF) * brightness, 0, 255);
        var a = (byte)Math.Clamp(((abgr >> 24) & 0xFF) * Math.Clamp(opacity, 0, 1), 0, 255);
        return ((uint)a << 24) | ((uint)b << 16) | ((uint)g << 8) | r;
    }

    private static uint Colour(uint abgr, float alpha) => Shade(abgr, 1f, alpha);

    private static uint Brightness(float brightness)
    {
        var v = (uint)Math.Clamp(255 * brightness, 0, 255);
        return 0xFF000000 | (v << 16) | (v << 8) | v;
    }

    private static uint Lerp(uint x, uint y, float t)
    {
        uint Ch(int shift) => (uint)Math.Clamp((((x >> shift) & 0xFF) * (1 - t)) + (((y >> shift) & 0xFF) * t), 0, 255) << shift;
        return Ch(0) | Ch(8) | Ch(16) | Ch(24);
    }

    public static Vector4 ToVector(uint abgr) => new((abgr & 0xFF) / 255f, ((abgr >> 8) & 0xFF) / 255f, ((abgr >> 16) & 0xFF) / 255f, ((abgr >> 24) & 0xFF) / 255f);

    public static uint FromVector(Vector4 v)
        => ((uint)(Math.Clamp(v.W, 0, 1) * 255) << 24) | ((uint)(Math.Clamp(v.Z, 0, 1) * 255) << 16) | ((uint)(Math.Clamp(v.Y, 0, 1) * 255) << 8)
           | (uint)(Math.Clamp(v.X, 0, 1) * 255);
}
