using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wardrobe.Contracts.Outfits;

namespace Wardrobe.Core.Outfits;

/// <summary>What Wardrobe had applied through Customize+ and Simple Heels before an outfit was worn, so Undo can put it back.</summary>
public sealed record ExternalBefore(bool BodyTouched, string? Body, bool HeelsTouched, string? Heels);

/// <summary>What the optional plugins add to a capture, and what could not be captured.</summary>
public sealed record ExternalCaptureResult(BodyScaleSnapshot? BodyScale, HeelsSnapshot? Heels, IReadOnlyList<string> Gaps);

/// <summary>
/// Customize+ (body scaling) and Simple Heels (offsets) for outfits: capture, restore, undo. Both are optional and independent of the mod
/// engine. Restoring only ever sets Wardrobe's own override on the local player (Customize+'s temporary profile, Simple Heels' assigned
/// character data); the user's profiles, templates and configuration are never edited, and applying again replaces the override rather
/// than adding to it. A part an outfit did not capture is left exactly as it is.
/// </summary>
public sealed class ExternalAppearanceService(IBodyScaleBridge? body = null, IHeelsBridge? heels = null) : IDisposable
{
    /// <summary>Customize+ profile JSON with no bone changes: "no body scaling".</summary>
    public const string NoBones = """{"Bones":{}}""";

    /// <summary>Simple Heels character data with no offsets: "no heel offset".</summary>
    public const string NoHeels = "{}";

    private readonly object gate = new();

    public IBodyScaleBridge? Body => body;
    public IHeelsBridge? Heels => heels;

    /// <summary>The bone JSON Wardrobe has set as the local player's temporary Customize+ profile, or null when none is set.</summary>
    public string? AppliedBody { get; private set; }

    /// <summary>The character data Wardrobe has assigned in Simple Heels, or null when none is assigned.</summary>
    public string? AppliedHeels { get; private set; }

    /// <summary>The outfit whose external settings are applied now (for the editor's "current" comparison).</summary>
    public string? AppliedFrom { get; private set; }

    public string? LastError { get; private set; }

    public bool BodyAvailable => body is { IsAvailable: true };
    public bool HeelsAvailable => heels is { IsAvailable: true };

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (body is not null)
            await body.RefreshAsync(ct).ConfigureAwait(false);
        if (heels is not null)
            await heels.RefreshAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads what applies to the character now. When Wardrobe's own override is active, that override is what the character shows (Simple
    /// Heels does not report assigned data back), so it is what gets captured. Never changes anything.
    /// </summary>
    public async Task<ExternalCaptureResult> CaptureAsync(bool captureBody, bool captureHeels, CancellationToken ct = default)
    {
        await RefreshAsync(ct).ConfigureAwait(false);
        var gaps = new List<string>();
        BodyScaleSnapshot? bodySnap = null;
        HeelsSnapshot? heelsSnap = null;

        if (captureBody)
        {
            if (AppliedBody is { } mine)
                bodySnap = BodyFromJson(mine, AppliedFrom is { } f ? $"Applied by Wardrobe from \"{f}\"" : "Applied by Wardrobe", DateTimeOffset.Now);
            else if (body is not { IsAvailable: true })
                gaps.Add($"Body scaling not captured: {body?.Info.Status ?? "Customize+ integration is not available"}.");
            else
            {
                var (r, s) = await body.CaptureAsync(ct).ConfigureAwait(false);
                if (r.Ok && s is not null)
                {
                    bodySnap = s;
                    if (s.State == ExternalCapture.Partial && s.Problem is { } p)
                        gaps.Add($"Customize+ partly captured: {p}");
                }
                else
                {
                    gaps.Add($"Body scaling not captured: {r.Error ?? "Customize+ returned nothing"}.");
                }
            }
        }

        if (captureHeels)
        {
            if (AppliedHeels is { } mine)
                heelsSnap = HeelsFromJson(mine, DateTimeOffset.Now);
            else if (heels is not { IsAvailable: true })
                gaps.Add($"Heels not captured: {heels?.Info.Status ?? "Simple Heels integration is not available"}.");
            else
            {
                var (r, s) = await heels.CaptureAsync(ct).ConfigureAwait(false);
                if (r.Ok && s is not null)
                    heelsSnap = s;
                else
                    gaps.Add($"Heels not captured: {r.Error ?? "Simple Heels returned nothing"}.");
            }
        }

        return new ExternalCaptureResult(bodySnap, heelsSnap, gaps);
    }

    /// <summary>What is applied now, to put back on Undo (only the parts <paramref name="snapshot"/> will change are marked touched).</summary>
    public ExternalBefore Remember(OutfitSnapshot? snapshot)
    {
        lock (gate)
            return new ExternalBefore(snapshot?.RestoresBodyScale == true, AppliedBody, snapshot?.RestoresHeels == true, AppliedHeels);
    }

    /// <summary>
    /// Applies the outfit's saved body scaling and heel offsets (the parts it captured and ticked). Run after the last redraw: both overrides
    /// are bound to the character, not to its draw object. Problems are reported, never thrown.
    /// </summary>
    public async Task ApplyAsync(Outfit outfit, List<string> problems, CancellationToken ct = default)
    {
        if (outfit.Snapshot is not { } s || (!s.RestoresBodyScale && !s.RestoresHeels))
            return;
        await RefreshAsync(ct).ConfigureAwait(false);

        if (s.RestoresBodyScale)
        {
            var json = s.BodyScale!.State == ExternalCapture.Nothing || s.BodyScale.BonesJson is null ? NoBones : s.BodyScale.BonesJson;
            await SetBodyAsync(json, problems, ct).ConfigureAwait(false);
        }

        if (s.RestoresHeels)
        {
            var json = s.Heels!.State == ExternalCapture.Nothing || s.Heels.Json is null ? NoHeels : s.Heels.Json;
            await SetHeelsAsync(json, problems, ct).ConfigureAwait(false);
        }

        AppliedFrom = outfit.Name;
    }

    /// <summary>Puts back what was applied before (removing Wardrobe's override where there was none).</summary>
    public async Task RestoreAsync(ExternalBefore before, List<string> problems, CancellationToken ct = default)
    {
        if (!before.BodyTouched && !before.HeelsTouched)
            return;
        await RefreshAsync(ct).ConfigureAwait(false);
        if (before.BodyTouched)
        {
            if (before.Body is { } b)
                await SetBodyAsync(b, problems, ct).ConfigureAwait(false);
            else
                await ClearBodyAsync(problems, ct).ConfigureAwait(false);
        }

        if (before.HeelsTouched)
        {
            if (before.Heels is { } h)
                await SetHeelsAsync(h, problems, ct).ConfigureAwait(false);
            else
                await ClearHeelsAsync(problems, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Removes both of Wardrobe's overrides (the user's own Customize+ and Simple Heels settings apply again).</summary>
    public async Task ClearAsync(List<string> problems, CancellationToken ct = default)
    {
        if (AppliedBody is not null)
            await ClearBodyAsync(problems, ct).ConfigureAwait(false);
        if (AppliedHeels is not null)
            await ClearHeelsAsync(problems, ct).ConfigureAwait(false);
    }

    private async Task SetBodyAsync(string json, List<string> problems, CancellationToken ct)
    {
        if (body is not { IsAvailable: true })
        {
            problems.Add($"Body scaling not restored: {body?.Info.Status ?? "Customize+ integration is not available"}.");
            return;
        }

        // Replace, never stack: Wardrobe's previous temporary profile goes first.
        if (AppliedBody is not null)
            await body.ClearAsync(ct).ConfigureAwait(false);
        var r = await body.ApplyAsync(json, ct).ConfigureAwait(false);
        if (r.Ok)
            AppliedBody = json;
        else
        {
            AppliedBody = null;
            problems.Add(LastError = $"Body scaling not restored: {r.Error}");
        }
    }

    private async Task ClearBodyAsync(List<string> problems, CancellationToken ct)
    {
        if (body is null)
            return;
        var r = await body.ClearAsync(ct).ConfigureAwait(false);
        if (r.Ok)
            AppliedBody = null;
        else
            problems.Add(LastError = $"Customize+ override not removed: {r.Error}");
    }

    private async Task SetHeelsAsync(string json, List<string> problems, CancellationToken ct)
    {
        if (heels is not { IsAvailable: true })
        {
            problems.Add($"Heels not restored: {heels?.Info.Status ?? "Simple Heels integration is not available"}.");
            return;
        }

        // Assigning replaces the previous assignment in Simple Heels, so offsets never add up.
        var r = await heels.ApplyAsync(json, ct).ConfigureAwait(false);
        if (r.Ok)
            AppliedHeels = json;
        else
            problems.Add(LastError = $"Heels not restored: {r.Error}");
    }

    private async Task ClearHeelsAsync(List<string> problems, CancellationToken ct)
    {
        if (heels is null)
            return;
        var r = await heels.ClearAsync(ct).ConfigureAwait(false);
        if (r.Ok)
            AppliedHeels = null;
        else
            problems.Add(LastError = $"Simple Heels override not removed: {r.Error}");
    }

    /// <summary>On unload: Wardrobe's overrides go, so nothing is left that Wardrobe can no longer undo.</summary>
    public void Dispose()
    {
        try
        {
            if (AppliedBody is not null)
                body?.ClearNow();
            if (AppliedHeels is not null)
                heels?.ClearNow();
        }
        catch (Exception)
        {
            // Unloading: the other plugin may be gone already.
        }

        AppliedBody = AppliedHeels = null;
    }

    // ───────────── snapshots from JSON (shared with the bridges) ─────────────

    public static string Hash(string json)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..16];

    /// <summary>Number of bones in Customize+ profile JSON ({"Bones":{name:{…}}}); 0 when unreadable.</summary>
    public static int BoneCount(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("Bones", out var bones) && bones.ValueKind == JsonValueKind.Object ? bones.EnumerateObject().Count() : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    public static BodyScaleSnapshot BodyFromJson(string json, string? name, DateTimeOffset at)
    {
        var bones = BoneCount(json);
        return new BodyScaleSnapshot(bones == 0 ? ExternalCapture.Nothing : ExternalCapture.Complete, null, name, [], bones == 0 ? null : json, bones,
            Hash(json), null, at);
    }

    /// <summary>Reads Simple Heels' character data: vertical offset ("DefaultOffset", omitted when 0), temporary offset, emote offsets.</summary>
    public static HeelsSnapshot HeelsFromJson(string json, DateTimeOffset at)
    {
        float offset = 0;
        var temp = false;
        var emotes = 0;
        string? problem = null;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? NoHeels : json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("DefaultOffset", out var o) && o.ValueKind == JsonValueKind.Number)
                    offset = o.GetSingle();
                temp = root.TryGetProperty("TempOffset", out var t) && t.ValueKind == JsonValueKind.Object;
                if (root.TryGetProperty("EmoteConfigs", out var e) && e.ValueKind == JsonValueKind.Array)
                    emotes = e.GetArrayLength();
            }
        }
        catch (JsonException ex)
        {
            problem = $"Simple Heels data could not be read: {ex.Message}";
        }

        var nothing = problem is null && MathF.Abs(offset) < 0.0001f && !temp && emotes == 0;
        return new HeelsSnapshot(problem is not null ? ExternalCapture.Partial : nothing ? ExternalCapture.Nothing : ExternalCapture.Complete,
            string.IsNullOrWhiteSpace(json) ? NoHeels : json, offset, temp, emotes, problem, at);
    }
}
