namespace Wardrobe.Contracts.Outfits;

/// <summary>What happens to the background when a screenshot is taken for an outfit.</summary>
public enum BackgroundMode
{
    // The screenshot as taken.
    Original = 0,
    // The character cut out with real transparency (local AI segmentation).
    Transparent = 1,
    // Cut out, then shown on the Wardrobe Studio background.
    Studio = 2,
}

/// <summary>
/// Background removal for a picture. <see cref="MaskFile"/> is a greyscale PNG the size of the original screenshot (white = character),
/// kept in Wardrobe's outfit-images folder next to the original, which is never changed. <see cref="Sensitivity"/> (0–1, 0.5 = as the model
/// saw it) keeps more (higher) or less (lower) of uncertain edges; <see cref="Feather"/> softens the edge in pixels; <see cref="Decontaminate"/>
/// removes background colour bleeding into hair and tail edges. <see cref="Enabled"/> false shows the original background again without
/// losing the mask.
/// </summary>
public sealed record PictureMask(
    string MaskFile,
    float Sensitivity = 0.5f,
    float Feather = 1f,
    bool Decontaminate = true,
    bool Enabled = true,
    string Method = PictureMask.IsnetAnime,
    IReadOnlyList<MaskStroke>? Strokes = null)
{
    public const string IsnetAnime = "isnet-anime";
}

/// <summary>
/// One dab of the Restore or Erase brush, in the original screenshot's coordinates: centre as fractions of its width and height, radius as
/// a fraction of its longer side. Applied in order after the model's mask, so brush work survives re-cropping and changes to sensitivity.
/// </summary>
public sealed record MaskStroke(float X, float Y, float Radius, bool Restore);

/// <summary>
/// The character's visible outline in a picture, as fractions (0–1) of its width and height, measured from the picture's transparency.
/// <see cref="CenterX"/> is the middle of the body (tails and held weapons pull it less than the outline's middle). The Cut flags say the
/// character touches that edge of the picture, so something may be missing there (never filled in).
/// </summary>
public sealed record CharacterBox(
    float Left,
    float Top,
    float Right,
    float Bottom,
    float CenterX,
    bool CutLeft = false,
    bool CutTop = false,
    bool CutRight = false,
    bool CutBottom = false)
{
    public float Width => Right - Left;
    public float Height => Bottom - Top;
}

public enum StudioFraming
{
    FullBody = 0,
    ThreeQuarter = 1,
    UpperBody = 2,
    Portrait = 3,
    // The picture as cropped, only placed on the background.
    Custom = 4,
}

public enum StudioAlignment
{
    Feet = 0,
    Head = 1,
    BodyCenter = 2,
    // Where the character is in the cropped picture.
    Original = 3,
}

public enum StudioScaling
{
    // Every character fills the same height of the card.
    Uniform = 0,
    // Characters keep their size relative to each other (meaningful only for screenshots taken from a similar camera distance).
    PreserveRelative = 1,
}

public enum StudioBackgroundKind
{
    // Wardrobe's own window shows through.
    Transparent = 0,
    Solid = 1,
    Linear = 2,
    Radial = 3,
    Image = 4,
    // The screenshot's own background (the mask is not applied).
    Original = 5,
}

/// <summary>Colours are packed like ImGui's (0xAABBGGRR).</summary>
public sealed record StudioBackground(
    StudioBackgroundKind Kind,
    uint ColorA = 0xFF262626,
    uint ColorB = 0xFF141414,
    float Opacity = 1f,
    float Brightness = 1f,
    float Vignette = 0f,
    string? ImageFile = null);

public sealed record StudioShadow(bool Enabled = false, float Opacity = 0.45f, float Softness = 0.6f);

/// <summary>
/// A reusable Wardrobe Studio look: how characters are framed and placed on the outfit card and what is drawn behind them. Paddings are
/// fractions of the card's height (top/bottom) or width (side). Zoom and offsets fine-tune the automatic framing. Presentation only:
/// nothing here changes a screenshot, a mod or the character.
/// </summary>
public sealed record StudioPreset(
    string Id,
    string Name,
    StudioFraming Framing,
    StudioAlignment Alignment,
    bool CenterHorizontally,
    StudioScaling Scaling,
    float PadTop,
    float PadBottom,
    float PadSide,
    StudioBackground Background,
    StudioShadow Shadow,
    bool Border = false,
    float Zoom = 1f,
    float OffsetX = 0f,
    float OffsetY = 0f,
    bool BuiltIn = false);

/// <summary>
/// One outfit's own Studio choice: a preset to use instead of the inherited one, and/or per-outfit adjustments on top of it.
/// <see cref="Off"/> shows this outfit's picture as it was cropped (no Studio).
/// </summary>
public sealed record StudioChoice(
    string? PresetId = null,
    StudioFraming? Framing = null,
    float Zoom = 1f,
    float OffsetX = 0f,
    float OffsetY = 0f,
    bool Off = false,
    // Ground shadow for this outfit (null = the preset's).
    bool? Shadow = null);

/// <summary>
/// Which preset applies where. Inheritance: the outfit's own choice, then its category, then its character profile, then
/// <see cref="Global"/>. <see cref="Enabled"/> false turns Studio presentation off everywhere (pictures show as cropped).
/// </summary>
public sealed record StudioAssignments(
    bool Enabled = true,
    string? Global = null,
    IReadOnlyDictionary<string, string>? Categories = null,
    IReadOnlyDictionary<long, string>? Profiles = null);
