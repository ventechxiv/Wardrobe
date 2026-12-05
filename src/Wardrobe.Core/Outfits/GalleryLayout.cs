using System.Numerics;

namespace Wardrobe.Core.Outfits;

/// <summary>Grid and picture maths for the outfit gallery (no UI types, so it can be tested).</summary>
public static class GalleryLayout
{
    /// <summary>Shape of the picture box on an outfit card (width ÷ height): portrait, 3 wide by 4 high.</summary>
    public const float CardAspect = 3f / 4f;

    /// <summary>How many cards of <paramref name="cardWidth"/> fit side by side in <paramref name="available"/> (at least one).</summary>
    public static int Columns(float available, float cardWidth, float gap)
        => cardWidth <= 0 ? 1 : Math.Max(1, (int)MathF.Floor((available + gap) / (cardWidth + gap)));

    /// <summary>Fit: the whole picture inside the box, shape kept, centred. Returns the offset inside the box and the drawn size.</summary>
    public static (Vector2 Offset, Vector2 Size) Fit(float pictureWidth, float pictureHeight, Vector2 box)
    {
        if (pictureWidth <= 0 || pictureHeight <= 0 || box.X <= 0 || box.Y <= 0)
            return (Vector2.Zero, Vector2.Zero);
        var aspect = pictureWidth / pictureHeight;
        var size = aspect > box.X / box.Y ? new Vector2(box.X, box.X / aspect) : new Vector2(box.Y * aspect, box.Y);
        return ((box - size) / 2, size);
    }

    /// <summary>Fill: the part of the picture (as texture coordinates) that covers the whole box with its shape kept, centred.</summary>
    public static (Vector2 Uv0, Vector2 Uv1) Fill(float pictureWidth, float pictureHeight, Vector2 box)
    {
        if (pictureWidth <= 0 || pictureHeight <= 0 || box.X <= 0 || box.Y <= 0)
            return (Vector2.Zero, Vector2.One);
        var aspect = pictureWidth / pictureHeight;
        var boxAspect = box.X / box.Y;
        if (aspect > boxAspect)
        {
            var w = boxAspect / aspect;
            return (new Vector2((1 - w) / 2, 0), new Vector2((1 + w) / 2, 1));
        }

        var h = aspect / boxAspect;
        return (new Vector2(0, (1 - h) / 2), new Vector2(1, (1 + h) / 2));
    }
}
