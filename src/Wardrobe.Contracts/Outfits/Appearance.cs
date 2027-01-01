namespace Wardrobe.Contracts.Outfits;

/// <summary>
/// What part of the character's appearance something affects. A mod can affect several (a dress with its own body mesh is Clothing and
/// Body; a face sculpt with lashes is Face and Eyes).
/// </summary>
[Flags]
public enum AppearanceCategory
{
    None = 0,
    Clothing = 1 << 0,
    Accessories = 1 << 1,
    Weapons = 1 << 2,
    Hair = 1 << 3,
    Body = 1 << 4,
    BodyScaling = 1 << 5,
    Face = 1 << 6,
    Skin = 1 << 7,
    Eyes = 1 << 8,
    RacialFeatures = 1 << 9,
    NailsTeeth = 1 << 10,
    AdvancedDyes = 1 << 11,
    ModSettings = 1 << 12,
    Dependencies = 1 << 13,
    Animations = 1 << 14,
    Audio = 1 << 15,
    Other = 1 << 16,

    Physical = Clothing | Accessories | Weapons | Hair | Body | BodyScaling | Face | Skin | Eyes | RacialFeatures | NailsTeeth,
    CompleteAppearance = Physical | AdvancedDyes | ModSettings | Dependencies,
    AppearanceOnly = Hair | Body | BodyScaling | Face | Skin | Eyes | RacialFeatures | NailsTeeth | ModSettings | Dependencies,
    ClothingOnly = Clothing | Accessories | Weapons | AdvancedDyes | ModSettings | Dependencies,
    All = CompleteAppearance | Animations | Audio | Other,
}

/// <summary>How Wardrobe knows a mod belongs to the look.</summary>
public enum ModEvidence
{
    /// <summary>The character had this mod's files loaded when the look was captured (the mod won those files).</summary>
    Verified = 0,

    /// <summary>Enabled and changes files of the captured parts, but could not be seen on the character (file swaps, metadata, not drawn).</summary>
    Inferred = 1,

    /// <summary>Added by hand.</summary>
    Manual = 2,
}

/// <summary>
/// What a mod contributes to a complete appearance snapshot: the parts it affects, how that is known, how many of the character's
/// loaded files it supplied, a few of those game paths (for the editor), and the mod's version when it was saved.
/// </summary>
public sealed record ModAppearance(AppearanceCategory Categories, ModEvidence Evidence, int WinningFiles, IReadOnlyList<string> SamplePaths, string? Version = null);

/// <summary>Whether an external plugin's part of the look was saved, and how completely.</summary>
public enum ExternalCapture
{
    /// <summary>Saved with every value the plugin reports (an independent copy; later edits in the plugin do not change it).</summary>
    Complete = 0,

    /// <summary>Saved: the plugin reported nothing applied (no body scaling / no heel offset). Wearing it removes Wardrobe's override.</summary>
    Nothing = 1,

    /// <summary>Some values were saved, others could not be read (see the snapshot's problem text).</summary>
    Partial = 2,
}

/// <summary>
/// Customize+ part of a look. <see cref="BonesJson"/> is Customize+'s own profile JSON (every enabled template merged into one bone set)
/// as returned by its IPC. Wearing the look ticks the saved <see cref="Templates"/> in <see cref="ProfileId"/> again (so later edits to those
/// templates show); <see cref="BonesJson"/> is the fallback when that profile or a ticked template no longer exists.
/// </summary>
public sealed record BodyScaleSnapshot(
    ExternalCapture State,
    Guid? ProfileId,
    string? ProfileName,
    IReadOnlyList<BodyScaleTemplate> Templates,
    string? BonesJson,
    int BoneCount,
    string? Hash,
    string? Problem,
    DateTimeOffset CapturedAt);

public sealed record BodyScaleTemplate(Guid Id, string Name, bool Enabled, int BoneCount);

/// <summary>
/// Simple Heels part of a look: the character data Simple Heels reports for the local player (its effective vertical offset for what was
/// worn, temporary offsets and emote offsets), as JSON. <see cref="Offset"/> is the vertical offset in it (0 = a captured zero offset).
/// </summary>
public sealed record HeelsSnapshot(
    ExternalCapture State,
    string? Json,
    float Offset,
    bool HasTemporaryOffset,
    int EmoteOffsets,
    string? Problem,
    DateTimeOffset CapturedAt);

/// <summary>Connection state of an optional plugin, for Diagnostics and the save dialog.</summary>
public sealed record IntegrationInfo(
    string Name,
    bool Available,
    string Status,
    string? ApiVersion,
    IReadOnlyList<string> Captures,
    IReadOnlyList<string> Restores,
    IReadOnlyList<string> Unsupported,
    string? LastError);

/// <summary>How a saved Customize+ profile compares with what Customize+ has now.</summary>
public enum SavedProfileStatus
{
    Unknown = 0,
    Same = 1,
    Modified = 2,
    Renamed = 3,
    Missing = 4,
}

/// <summary>
/// Customize+ for the local player only. Restoring ticks and unticks the templates of the saved profile (Customize+'s own template
/// switches, through its IPC), so the profile stays editable in Customize+. Only when that profile or one of its saved templates is gone
/// does it fall back to Customize+'s temporary profile for the character (which Customize+ shows as locked until it is removed); applying
/// again replaces Wardrobe's temporary profile instead of adding another.
/// </summary>
public interface IBodyScaleBridge
{
    IntegrationInfo Info { get; }
    bool IsAvailable { get; }

    /// <summary>Changes each time Customize+ stops. Temporary profiles are kept in memory only, so one set before is gone then.</summary>
    int Session { get; }

    /// <summary>Customize+ reported a change to the local player's active profile (or it was loaded/unloaded).</summary>
    event Action? Changed;

    Task RefreshAsync(CancellationToken ct = default);

    /// <summary>The profile that applies to the local player now, with its merged bone data. Never changes anything.</summary>
    Task<(BridgeResult Result, BodyScaleSnapshot? Snapshot)> CaptureAsync(CancellationToken ct = default);

    /// <summary>Sets <paramref name="bonesJson"/> as the local player's temporary profile (replacing Wardrobe's previous one).</summary>
    Task<BridgeResult> ApplyAsync(string bonesJson, CancellationToken ct = default);

    /// <summary>Removes the temporary profile from the local player; their own profile applies again.</summary>
    Task<BridgeResult> ClearAsync(CancellationToken ct = default);

    /// <summary>The same, synchronously; only for plugin shutdown, which already runs on the framework thread.</summary>
    BridgeResult ClearNow();

    /// <summary>The templates of one of the user's profiles and whether each is ticked now. Never changes anything.</summary>
    Task<(BridgeResult Result, IReadOnlyList<BodyScaleTemplate>? Templates)> GetTemplatesAsync(Guid profile, CancellationToken ct = default);

    /// <summary>Ticks or unticks one template in one of the user's profiles (Customize+ saves it like a click in its window).</summary>
    Task<BridgeResult> SetTemplateEnabledAsync(Guid profile, Guid template, bool enabled, CancellationToken ct = default);

    /// <summary>The profile that applies to the local player now (null when none, or on error).</summary>
    Task<Guid?> GetActiveProfileIdAsync(CancellationToken ct = default);

    /// <summary>Whether the saved profile still exists, was renamed or edited since.</summary>
    Task<SavedProfileStatus> CompareAsync(BodyScaleSnapshot saved, CancellationToken ct = default);

    /// <summary>Opens Customize+'s window (its own chat command).</summary>
    void Open();
}

/// <summary>
/// Simple Heels for the local player only. Restoring assigns the saved character data to the local player through Simple Heels' IPC
/// (the same way it receives synced players' data); the user's own Simple Heels configuration is never changed.
/// </summary>
public interface IHeelsBridge
{
    IntegrationInfo Info { get; }
    bool IsAvailable { get; }

    /// <summary>Changes each time Simple Heels stops. It keeps assigned data in memory only, so what was assigned before is gone then.</summary>
    int Session { get; }

    /// <summary>Simple Heels reported a change of the local player's data (or it was loaded/unloaded).</summary>
    event Action? Changed;

    Task RefreshAsync(CancellationToken ct = default);

    Task<(BridgeResult Result, HeelsSnapshot? Snapshot)> CaptureAsync(CancellationToken ct = default);

    /// <summary>Assigns saved data to the local player (an empty object means "no offset").</summary>
    Task<BridgeResult> ApplyAsync(string json, CancellationToken ct = default);

    /// <summary>Removes the assigned data; the user's own Simple Heels configuration applies again.</summary>
    Task<BridgeResult> ClearAsync(CancellationToken ct = default);

    /// <summary>The same, synchronously; only for plugin shutdown, which already runs on the framework thread.</summary>
    BridgeResult ClearNow();

    void Open();
}
