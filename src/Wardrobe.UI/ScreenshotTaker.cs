using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Wardrobe.Contracts.Imports;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Imaging;
using Wardrobe.Core.Outfits;

namespace Wardrobe.UI;

/// <summary>
/// "Take Screenshot" for outfits: the remembered capture options, their compact settings panel, the countdown overlay, and starting a
/// capture. The capture itself is <see cref="ScreenshotCapture"/> (ticked by the plugin's framework update).
/// </summary>
public sealed class ScreenshotTaker(ScreenshotCapture capture, ISettingsStore settings)
{
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);

    private ScreenshotSettings options = new();
    private Task? load;
    private volatile ScreenshotSettings? loaded;

    public ScreenshotCapture Capture => capture;

    public ScreenshotSettings Options
    {
        get
        {
            Load();
            return options;
        }
    }

    private void Load()
    {
        load ??= Task.Run(async () =>
        {
            try
            {
                if (await settings.GetAsync(ScreenshotCapture.SettingsKey).ConfigureAwait(false) is { } json
                    && JsonSerializer.Deserialize<ScreenshotSettings>(json) is { } s)
                    loaded = s.Remember ? s.Normalised() : new ScreenshotSettings(Remember: false);
            }
            catch (JsonException)
            {
                // Unreadable: keep the defaults.
            }
        });
        if (loaded is { } l)
        {
            loaded = null;
            options = l;
        }
    }

    private void Set(ScreenshotSettings s)
    {
        options = s;
        var json = JsonSerializer.Serialize(s);
        _ = settings.SetAsync(ScreenshotCapture.SettingsKey, json); // in order; saves in the background
    }

    /// <summary>
    /// Takes a screenshot with the current options. <paramref name="onFile"/> gets the new file in outfit-images, <paramref name="onError"/>
    /// the reason it failed (not called when the user cancelled). Both run on the framework thread. False when one is already running.
    /// </summary>
    public bool Take(Action<string, NormalRect?> onFile, Action<string> onError)
        => capture.Start(Options, r =>
        {
            if (r.File is { } f)
                onFile(f, r.Player);
            else if (!r.Cancelled)
                onError(r.Error ?? "The screenshot could not be taken.");
        });

    /// <summary>
    /// What the crop editor should do with a new screenshot, from the background settings: remove the background (with the player's
    /// screen position as the hint) and which Studio presentation the outfit gets.
    /// </summary>
    public BackgroundRequest? BackgroundFor(NormalRect? player)
    {
        var s = Options;
        if (s.Background == BackgroundMode.Original)
            return null;
        var studio = new StudioChoice(
            PresetId: s.Background == BackgroundMode.Transparent ? "transparent" : null,
            Framing: s.AutoFrame ? null : StudioFraming.Custom,
            Shadow: s.GroundShadow ? true : null);
        return new BackgroundRequest(true, player, s.RefineEdges, studio);
    }

    /// <summary>The compact settings panel (background, delay and switches), for the Save Outfit window.</summary>
    public void DrawSettings(float width)
    {
        var s = Options;
        ImGui.TextUnformatted("Background mode");
        foreach (var (mode, label, tip) in new[]
                 {
                     (BackgroundMode.Original, "Original screenshot", "Keep the scene behind your character."),
                     (BackgroundMode.Transparent, "No background",
                         "Cut your character out with real transparency (on your PC; nothing is uploaded). The card shows no backdrop."),
                     (BackgroundMode.Studio, "Studio background", "Cut your character out and show it on your Wardrobe Studio backdrop."),
                 })
        {
            if (ImGui.RadioButton(label, s.Background == mode))
                Set(s = s with { Background = mode });
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(tip);
        }

        if (s.Background != BackgroundMode.Original)
        {
            Check("Auto-center character", s.AutoFrame, v => s with { AutoFrame = v },
                "Frame the character automatically on the card (full body, feet on a common line, centred). Off: shown as cropped.");
            Check("Refine hair and tail edges", s.RefineEdges, v => s with { RefineEdges = v },
                "Take the old background's colour out of soft edges, so no fringe shows on the new background.");
            Check("Add ground shadow", s.GroundShadow, v => s with { GroundShadow = v }, "A soft shadow under the feet on the card (display only).");
        }

        ImGui.Separator();
        ImGui.TextUnformatted("Capture delay");
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##capturedelay", DelayName(s.DelaySeconds)))
        {
            foreach (var d in ScreenshotSettings.Delays)
                if (ImGui.Selectable(DelayName(d), d == s.DelaySeconds))
                    Set(s with { DelaySeconds = d });
            ImGui.EndCombo();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Time to move the camera, pose or start an emote before the picture is taken. Esc cancels the countdown.");
        Check("Hide Wardrobe", s.HideWardrobe, v => s with { HideWardrobe = v },
            "Hide Wardrobe's windows while the screenshot is taken. Plugin windows (Wardrobe's and others') never appear in the picture either way.");
        Check("Hide game UI", s.HideHud, v => s with { HideHud = v },
            "Hide the game's HUD for the picture and put it back exactly as it was afterwards.");
        Check("Open crop editor", s.OpenEditor, v => s with { OpenEditor = v }, "Crop the new screenshot before it is used.");
        Check("Play sound", s.PlaySound, v => s with { PlaySound = v }, "A short chime when the screenshot was taken.");
        Check("Remember these settings", s.Remember, v => s with { Remember = v }, "Keep these choices after restarting the game.");
    }

    private void Check(string label, bool value, Func<bool, ScreenshotSettings> with, string tip)
    {
        if (ImGui.Checkbox(label, ref value))
            Set(with(value));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tip);
    }

    private static string DelayName(int seconds) => seconds == 0 ? "Instant" : $"{seconds} seconds";

    /// <summary>The small countdown at the top of the screen (drawn by the plugin even while Wardrobe's windows are hidden).</summary>
    public void DrawOverlay()
    {
        if (capture.Stage != CaptureStage.Countdown || capture.SecondsLeft <= 0)
            return;
        var scale = ImGuiHelpers.GlobalScale;
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.Pos + new Vector2(viewport.Size.X / 2, 40 * scale), ImGuiCond.Always, new Vector2(0.5f, 0));
        ImGui.SetNextWindowBgAlpha(0.75f);
        const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings
                                       | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav;
        if (ImGui.Begin("##wardrobecountdown", flags))
        {
            ImGui.TextUnformatted($"Outfit screenshot in {capture.SecondsLeft}…");
            ImGui.TextColored(Dim, "Esc to cancel");
            ImGui.SameLine();
            if (ImGui.SmallButton("Cancel"))
                capture.Cancel();
        }

        ImGui.End();
    }
}
