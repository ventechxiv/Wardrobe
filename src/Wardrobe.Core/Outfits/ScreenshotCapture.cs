namespace Wardrobe.Core.Outfits;

/// <summary>Remembered screenshot options (settings key <see cref="ScreenshotCapture.SettingsKey"/>).</summary>
public sealed record ScreenshotSettings(
    int DelaySeconds = 0,
    bool HideWardrobe = true,
    bool HideHud = true,
    bool OpenEditor = true,
    bool PlaySound = true,
    bool Remember = true,
    Wardrobe.Contracts.Outfits.BackgroundMode Background = Wardrobe.Contracts.Outfits.BackgroundMode.Original,
    bool AutoFrame = true,
    bool RefineEdges = true,
    bool GroundShadow = false)
{
    public static readonly IReadOnlyList<int> Delays = [0, 3, 5, 10];

    public ScreenshotSettings Normalised() => this with { DelaySeconds = Delays.Contains(DelaySeconds) ? DelaySeconds : 0 };
}

/// <summary>What the game side of a screenshot needs (implemented with Dalamud in the plugin; faked in tests).</summary>
public interface ICaptureHost
{
    /// <summary>Whether the game's HUD is hidden now (by the user or by Wardrobe).</summary>
    bool HudHidden { get; }

    /// <summary>Hides or shows the game's HUD. Called on the framework thread only.</summary>
    void SetHudHidden(bool hidden);

    /// <summary>True while the cancel key (Escape) is held.</summary>
    bool CancelKeyDown { get; }

    /// <summary>False while logged out or on a loading screen (no clean frame to take).</summary>
    bool CanCapture { get; }

    void PlayShutterSound();

    /// <summary>
    /// Roughly where the player's character is on screen (fractions 0–1 of the screen), or null when it cannot be told. Read on the
    /// framework thread just before the frame is taken; used to find the character for background removal.
    /// </summary>
    Imaging.NormalRect? PlayerOnScreen();

    /// <summary>
    /// Captures the rendered game scene (without plugin windows) at full resolution into Wardrobe's outfit-images folder and returns the
    /// new file name. Started on the framework thread. Throws with a readable message on failure (also for a black frame).
    /// </summary>
    Task<string> GrabAsync(CancellationToken ct);
}

public enum CaptureStage
{
    Idle,
    Countdown,
    Hiding,
    Capturing,
}

/// <summary>The end of a screenshot: the new file in outfit-images, or why there is none (Cancelled = the user stopped it).</summary>
public sealed record CaptureResult(string? File, string? Error, bool Cancelled = false, Imaging.NormalRect? Player = null)
{
    public bool Ok => File is not null;
}

/// <summary>
/// One in-game screenshot at a time: optional countdown (to pose or move the camera; Escape cancels), then the HUD is hidden if asked,
/// a few frames pass so a clean frame is drawn, the frame is captured, and the HUD is put back exactly as it was — only if Wardrobe
/// hid it and it is still hidden, never toggled blindly. The HUD is restored on success, failure, timeout, cancel and dispose. Drive it
/// with <see cref="Tick"/> from the game's framework update (never blocks: the capture itself is a task).
/// </summary>
public sealed class ScreenshotCapture(ICaptureHost host, TimeProvider? clock = null) : IDisposable
{
    public const string SettingsKey = "ui.screenshot";

    /// <summary>Frames to wait after hiding the HUD before capturing, so the hidden HUD is really gone from the picture.</summary>
    public const int SettleFrames = 4;

    /// <summary>How long a capture may wait for a loading screen to end, or for the frame itself.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private ScreenshotSettings settings = new();
    private Action<CaptureResult>? done;
    private DateTimeOffset shootAt;
    private DateTimeOffset deadline;
    private int settle;
    private bool hidHud;
    private bool cancelWasDown;
    private Task<string>? grab;
    private Imaging.NormalRect? player;
    private CancellationTokenSource? cts;

    public CaptureStage Stage { get; private set; } = CaptureStage.Idle;

    public bool IsActive => Stage != CaptureStage.Idle;

    /// <summary>Wardrobe's own windows stay hidden while this is true (the picture must not show them, and the user sees the scene).</summary>
    public bool HidesWardrobe => IsActive && settings.HideWardrobe;

    /// <summary>Whole seconds left in the countdown (0 when not counting down).</summary>
    public int SecondsLeft => Stage == CaptureStage.Countdown ? Math.Max(0, (int)Math.Ceiling((shootAt - time.GetUtcNow()).TotalSeconds)) : 0;

    /// <summary>Starts a screenshot. False (and nothing happens) when one is already being taken.</summary>
    public bool Start(ScreenshotSettings options, Action<CaptureResult> onDone)
    {
        if (IsActive)
            return false;
        settings = options.Normalised();
        done = onDone;
        hidHud = false;
        grab = null;
        cts = new CancellationTokenSource();
        cancelWasDown = host.CancelKeyDown; // a key already held does not cancel
        var now = time.GetUtcNow();
        shootAt = now + TimeSpan.FromSeconds(settings.DelaySeconds);
        deadline = shootAt + Timeout;
        Stage = CaptureStage.Countdown;
        return true;
    }

    /// <summary>Stops the screenshot (Escape, the countdown's Cancel button, the dialog closing). The HUD is restored.</summary>
    public void Cancel() => Finish(new CaptureResult(null, null, Cancelled: true));

    /// <summary>Advances the sequence; call once per framework update on the framework thread.</summary>
    public void Tick()
    {
        if (!IsActive)
            return;

        var down = host.CancelKeyDown;
        var pressed = down && !cancelWasDown;
        cancelWasDown = down;
        if (pressed && Stage is CaptureStage.Countdown or CaptureStage.Hiding)
        {
            Cancel();
            return;
        }

        var now = time.GetUtcNow();
        switch (Stage)
        {
            case CaptureStage.Countdown:
                if (now < shootAt)
                    return;
                if (!host.CanCapture)
                {
                    // Loading screen or logged out: wait for a real frame, but not forever.
                    if (now >= deadline)
                        Finish(new CaptureResult(null, "The game was loading or not logged in, so no screenshot was taken."));
                    return;
                }

                if (settings.HideHud && !host.HudHidden)
                {
                    host.SetHudHidden(true);
                    hidHud = true;
                }

                settle = settings.HideHud ? SettleFrames : 1;
                Stage = CaptureStage.Hiding;
                return;

            case CaptureStage.Hiding:
                if (--settle > 0)
                    return;
                if (!host.CanCapture)
                {
                    Finish(new CaptureResult(null, "A loading screen started, so no screenshot was taken."));
                    return;
                }

                Stage = CaptureStage.Capturing;
                deadline = now + Timeout;
                try
                {
                    player = host.PlayerOnScreen();
                    grab = host.GrabAsync(cts!.Token);
                }
                catch (Exception ex)
                {
                    Finish(new CaptureResult(null, ex.Message));
                }

                return;

            case CaptureStage.Capturing:
                if (grab is null)
                    return;
                if (!grab.IsCompleted)
                {
                    if (now >= deadline)
                    {
                        cts?.Cancel();
                        Finish(new CaptureResult(null, "Taking the screenshot timed out."));
                    }

                    return;
                }

                if (grab.IsCompletedSuccessfully)
                {
                    if (settings.PlaySound)
                        host.PlayShutterSound();
                    Finish(new CaptureResult(grab.Result, null, Player: player));
                }
                else
                    Finish(new CaptureResult(null, grab.Exception?.GetBaseException().Message ?? "The screenshot could not be taken."));
                return;
        }
    }

    /// <summary>Puts the HUD back as it was: shown again only if Wardrobe hid it and it is still hidden.</summary>
    private void RestoreHud()
    {
        if (hidHud && host.HudHidden)
            host.SetHudHidden(false);
        hidHud = false;
    }

    private void Finish(CaptureResult result)
    {
        if (!IsActive)
            return;
        RestoreHud();
        Stage = CaptureStage.Idle;
        var late = grab;
        if (result.File is null && late is { IsCompleted: false })
            cts?.Cancel(); // a capture still running is not used
        cts = null; // not disposed: a capture still running may hold its token
        grab = null;
        var callback = done;
        done = null;
        callback?.Invoke(result);
    }

    public void Dispose()
    {
        if (IsActive)
            Finish(new CaptureResult(null, "Wardrobe was unloaded.", Cancelled: true));
    }
}
