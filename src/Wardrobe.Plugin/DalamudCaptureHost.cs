using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using Wardrobe.Contracts.Automation;
using Wardrobe.Core.Outfits;

namespace Wardrobe.Plugin;

/// <summary>
/// The game side of an outfit screenshot. The frame comes from Dalamud's <c>ITextureProvider.CreateFromImGuiViewportAsync</c> on the
/// main viewport with <c>TakeBeforeImGuiRender</c>: the game's own rendered scene (HUD included unless hidden) before any Dalamud or
/// plugin window is drawn, at the game's full resolution — no desktop capture, no hooks. It is saved losslessly as PNG through Dalamud's
/// WIC encoder into Wardrobe's outfit-images folder (never the game's screenshot folder). The HUD is hidden with the game's own UI
/// visibility switch (<c>RaptureAtkModule.SetUiVisibility</c>, the same one Scroll Lock uses); its state is read from
/// <c>IGameGui.GameUiHidden</c>.
/// </summary>
public sealed class DalamudCaptureHost(ITextureProvider textures, ITextureReadbackProvider readback, IGameGui gameGui, IKeyState keys,
    IGameStateSource state, OutfitImages images, IObjectTable objects) : ICaptureHost
{
    // DXGI_FORMAT_B8G8R8A8_UNORM
    private const int Bgra8 = 87;

    // Chat sound effect <se.6>, a short chime, as the shutter confirmation.
    private const uint ShutterSound = 6;

    /// <summary>The main viewport id, refreshed by the plugin every drawn frame (ImGui is only read while drawing).</summary>
    public static uint MainViewportId { get; set; }

    /// <summary>The main viewport's size in pixels, refreshed with <see cref="MainViewportId"/>.</summary>
    public static System.Numerics.Vector2 MainViewportSize { get; set; }

    /// <summary>Where the game's picture starts on the desktop (not 0 when Dalamud windows may leave the game window).</summary>
    public static System.Numerics.Vector2 MainViewportPos { get; set; }

    public bool HudHidden => gameGui.GameUiHidden;

    public unsafe void SetHudHidden(bool hidden)
    {
        var ui = UIModule.Instance();
        if (ui is null)
            return;
        var atk = ui->GetRaptureAtkModule();
        if (atk is not null)
            atk->SetUiVisibility(!hidden);
    }

    public bool CancelKeyDown => keys[VirtualKey.ESCAPE];

    public bool CanCapture => (state.Blocks & (GameBlock.NotLoggedIn | GameBlock.BetweenAreas | GameBlock.Loading)) == 0;

    public void PlayShutterSound() => UIGlobals.PlayChatSoundEffect(ShutterSound);

    /// <summary>
    /// The player's feet and a point well above the head projected with <c>IGameGui.WorldToScreen</c> (Dalamud API 15) from
    /// <c>IObjectTable.LocalPlayer.Position</c>. The height above the feet (2.6 yalms) is generous on purpose: it only tells background
    /// removal where to look, and covers tall races and hats; the width is taken from that height.
    /// </summary>
    public Wardrobe.Core.Imaging.NormalRect? PlayerOnScreen()
    {
        var size = MainViewportSize;
        if (objects.LocalPlayer is not { } me || size.X <= 0 || size.Y <= 0)
            return null;
        var feet = me.Position;
        if (!gameGui.WorldToScreen(feet, out var f) | !gameGui.WorldToScreen(feet + new System.Numerics.Vector3(0, 2.6f, 0), out var top))
            return null;
        (f, top) = (f - MainViewportPos, top - MainViewportPos); // WorldToScreen answers in desktop coordinates
        var height = Math.Max(8f, f.Y - top.Y);
        var width = height * 0.8f;
        var x = (f.X - width / 2) / size.X;
        var y = top.Y / size.Y;
        var r = new Wardrobe.Core.Imaging.NormalRect(Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1), width / size.X, (height * 1.06f) / size.Y);
        return r.Width > 0.01f && r.Height > 0.02f ? r : null;
    }

    public Task<string> GrabAsync(CancellationToken ct)
    {
        var args = new ImGuiViewportTextureArgs { ViewportId = MainViewportId, TakeBeforeImGuiRender = true, KeepTransparency = false };
        var capture = textures.CreateFromImGuiViewportAsync(args, "Wardrobe outfit screenshot", ct);
        return Task.Run(async () =>
        {
            using var frame = await capture.ConfigureAwait(false);
            if (frame.Width <= 0 || frame.Height <= 0)
                throw new InvalidOperationException("The game returned an empty frame.");

            // A black (not yet drawn) frame is not a screenshot.
            var (spec, raw) = await readback.GetRawImageAsync(frame, new TextureModificationArgs { DxgiFormat = Bgra8 }, true, ct).ConfigureAwait(false);
            if (FrameCheck.IsBlank(new PixelImage(spec.Width, spec.Height, spec.Pitch, raw)))
                throw new InvalidOperationException("The captured frame was black. Try again once the scene is visible.");

            var png = readback.GetSupportedImageEncoderInfos().FirstOrDefault(c => c.Extensions.Any(e => e.Equals(".png", StringComparison.OrdinalIgnoreCase)))
                      ?? throw new InvalidOperationException("Dalamud offers no PNG encoder, so the screenshot cannot be saved.");
            var (name, path) = images.Reserve(".png");
            try
            {
                await readback.SaveToFileAsync(frame, png.ContainerGuid, path, null, true, ct).ConfigureAwait(false);
                if (!new FileInfo(path).Exists || new FileInfo(path).Length == 0)
                    throw new InvalidOperationException("The screenshot file was not written.");
                ct.ThrowIfCancellationRequested();
                return name;
            }
            catch
            {
                // Not used: remove Wardrobe's own half-made copy.
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }, ct);
    }
}
