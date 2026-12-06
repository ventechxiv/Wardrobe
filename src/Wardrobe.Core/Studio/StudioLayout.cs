using System.Numerics;
using Wardrobe.Contracts.Outfits;

namespace Wardrobe.Core.Studio;

/// <summary>Where a picture is drawn on an outfit card, in card pixels (it may reach past the card; the card clips it).</summary>
/// <param name="Character">The character's outline on the card (the whole picture when it has no transparency).</param>
/// <param name="Warnings">Parts of the character the screenshot does not contain for this framing (never filled in).</param>
public sealed record StudioPlacement(Vector2 Min, Vector2 Max, Vector2 CharacterMin, Vector2 CharacterMax, bool Framed, IReadOnlyList<string> Warnings)
{
    /// <summary>Centre and width of the ground shadow under the feet.</summary>
    public (Vector2 Center, float Width) Ground => (new Vector2((CharacterMin.X + CharacterMax.X) / 2, CharacterMax.Y), (CharacterMax.X - CharacterMin.X) * 0.7f);
}

/// <summary>
/// Automatic framing for Wardrobe Studio: scales and places a transparent character picture on a card from its measured outline
/// (<see cref="CharacterBox"/>). Uniform scale only — never stretched. Framing presets cut the character at approximate body proportions
/// (an adult figure: knees ≈ 72 % and waist ≈ 48 % of the height from the top of the head, head and shoulders ≈ 28 %); for small or
/// stylised races these are estimates, adjustable with zoom and offsets. Pure maths, safe to call every frame.
/// </summary>
public static class StudioLayout
{
    public static float FramedFraction(StudioFraming f) => f switch
    {
        StudioFraming.ThreeQuarter => 0.72f,
        StudioFraming.UpperBody => 0.48f,
        StudioFraming.Portrait => 0.28f,
        _ => 1f,
    };

    /// <param name="picture">The shown picture's size in pixels.</param>
    /// <param name="character">Its measured character, or null (no transparency: the picture is fitted whole).</param>
    /// <param name="card">The card's picture box in pixels.</param>
    /// <param name="referenceHeight">
    /// For <see cref="StudioScaling.PreserveRelative"/>: the tallest character height (fraction of its picture) among the cards shown
    /// together; others are drawn smaller in proportion. Ignored for uniform scaling.
    /// </param>
    public static StudioPlacement Place(Vector2 picture, CharacterBox? character, Vector2 card, StudioPreset preset, StudioChoice? choice = null,
        float referenceHeight = 0f)
    {
        var framing = choice?.Framing ?? preset.Framing;
        var zoom = Math.Clamp(preset.Zoom * (choice?.Zoom ?? 1f), 0.2f, 5f);
        var offset = new Vector2((preset.OffsetX + (choice?.OffsetX ?? 0)) * card.X, (preset.OffsetY + (choice?.OffsetY ?? 0)) * card.Y);

        if (character is null || framing == StudioFraming.Custom || preset.Alignment == StudioAlignment.Original || picture.X <= 0 || picture.Y <= 0)
        {
            // Whole picture, fitted inside the card and centred.
            var fit = picture.X > 0 && picture.Y > 0 ? Math.Min(card.X / picture.X, card.Y / picture.Y) * zoom : 1f;
            var size = picture * fit;
            var min = (card - size) / 2 + offset;
            var cmin = character is null ? min : min + new Vector2(character.Left, character.Top) * size;
            var cmax = character is null ? min + size : min + new Vector2(character.Right, character.Bottom) * size;
            return new StudioPlacement(min, min + size, cmin, cmax, false, []);
        }

        var frac = FramedFraction(framing);
        var charH = character.Height * picture.Y;
        var charW = character.Width * picture.X;
        var availH = card.Y * Math.Max(0.05f, 1 - preset.PadTop - preset.PadBottom);
        var availW = card.X * Math.Max(0.05f, 1 - 2 * preset.PadSide);

        var reference = preset.Scaling == StudioScaling.PreserveRelative && referenceHeight > character.Height ? referenceHeight * picture.Y : charH;
        var scale = availH / Math.Max(1f, reference * frac);
        if (framing == StudioFraming.FullBody)
            scale = Math.Min(scale, availW / Math.Max(1f, charW)); // ears, tails and weapons stay on the card
        scale *= zoom;

        // Vertical: full body stands on a common baseline; closer framings line up heads.
        var align = preset.Alignment;
        if (framing != StudioFraming.FullBody && align == StudioAlignment.Feet)
            align = StudioAlignment.Head;
        var topPx = character.Top * picture.Y;
        var bottomPx = character.Bottom * picture.Y;
        float topOnCard = align switch
        {
            StudioAlignment.Feet => card.Y * (1 - preset.PadBottom) - charH * scale,
            StudioAlignment.BodyCenter => card.Y * preset.PadTop + (availH - Math.Min(availH, charH * frac * scale)) / 2,
            _ => card.Y * preset.PadTop,
        };

        // Horizontal: body centre on the card's centre, or where it was in the picture.
        var centerPx = character.CenterX * picture.X;
        var centerOnCard = preset.CenterHorizontally ? card.X / 2 : character.CenterX * card.X;

        var min2 = new Vector2(centerOnCard - centerPx * scale, topOnCard - topPx * scale) + offset;
        var max2 = min2 + picture * scale;
        var charMin = min2 + new Vector2(character.Left * picture.X, topPx) * scale;
        var charMax = min2 + new Vector2(character.Right * picture.X, bottomPx) * scale;

        var warnings = new List<string>();
        if (character.CutTop)
            warnings.Add("The top of the character (head, ears or horns) is outside the screenshot.");
        if (character.CutBottom && framing == StudioFraming.FullBody)
            warnings.Add("The feet are outside the screenshot, so full-body framing cannot show them.");
        if (character.CutLeft || character.CutRight)
            warnings.Add("Part of the character is outside the screenshot at the side.");
        return new StudioPlacement(min2, max2, charMin, charMax, true, warnings);
    }
}
