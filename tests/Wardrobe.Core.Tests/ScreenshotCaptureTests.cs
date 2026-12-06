using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;
using Xunit;

namespace Wardrobe.Core.Tests;

public sealed class ScreenshotCaptureTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public void Advance(double seconds) => Now = Now.AddSeconds(seconds);
    }

    private sealed class Host : ICaptureHost
    {
        public Wardrobe.Core.Imaging.NormalRect? PlayerOnScreen() => null;

        public bool HudHidden { get; set; }
        public List<bool> HudCalls { get; } = [];
        public bool CancelKeyDown { get; set; }
        public bool CanCapture { get; set; } = true;
        public int Sounds;
        public int Grabs;
        public bool HudHiddenWhenGrabbed;
        public TaskCompletionSource<string> Next { get; set; } = new();

        public void SetHudHidden(bool hidden)
        {
            HudCalls.Add(hidden);
            HudHidden = hidden;
        }

        public void PlayShutterSound() => Sounds++;

        public Task<string> GrabAsync(CancellationToken ct)
        {
            Grabs++;
            HudHiddenWhenGrabbed = HudHidden;
            return Next.Task;
        }
    }

    private static (ScreenshotCapture Capture, Host Host, Clock Clock, List<CaptureResult> Results) Rig()
    {
        var host = new Host();
        var clock = new Clock();
        return (new ScreenshotCapture(host, clock), host, clock, []);
    }

    private static void Ticks(ScreenshotCapture c, int n)
    {
        for (var i = 0; i < n; i++)
            c.Tick();
    }

    [Fact]
    public void Instant_capture_hides_the_hud_waits_for_clean_frames_then_restores_it()
    {
        var (capture, host, _, results) = Rig();
        Assert.True(capture.Start(new ScreenshotSettings(), results.Add));
        Assert.True(capture.HidesWardrobe);

        capture.Tick(); // hides the HUD
        Assert.Equal([true], host.HudCalls);
        Ticks(capture, ScreenshotCapture.SettleFrames - 1);
        Assert.Equal(0, host.Grabs); // still settling
        capture.Tick();
        Assert.Equal(1, host.Grabs);
        Assert.True(host.HudHiddenWhenGrabbed);

        host.Next.SetResult("shot.png");
        capture.Tick();
        Assert.Equal("shot.png", Assert.Single(results).File);
        Assert.Equal([true, false], host.HudCalls); // put back
        Assert.False(host.HudHidden);
        Assert.Equal(1, host.Sounds);
        Assert.False(capture.IsActive);
        Assert.False(capture.HidesWardrobe);
    }

    [Fact]
    public void A_hud_the_user_had_hidden_stays_hidden()
    {
        var (capture, host, _, results) = Rig();
        host.HudHidden = true;
        capture.Start(new ScreenshotSettings(), results.Add);
        Ticks(capture, ScreenshotCapture.SettleFrames + 1);
        host.Next.SetResult("shot.png");
        capture.Tick();
        Assert.Empty(host.HudCalls); // never toggled
        Assert.True(host.HudHidden);
        Assert.True(Assert.Single(results).Ok);
    }

    [Fact]
    public void Hud_is_left_alone_when_not_asked_and_sound_can_be_off()
    {
        var (capture, host, _, results) = Rig();
        capture.Start(new ScreenshotSettings(HideHud: false, PlaySound: false, HideWardrobe: false), results.Add);
        Assert.False(capture.HidesWardrobe);
        Ticks(capture, 2);
        Assert.Equal(1, host.Grabs);
        host.Next.SetResult("shot.png");
        capture.Tick();
        Assert.Empty(host.HudCalls);
        Assert.Equal(0, host.Sounds);
    }

    [Fact]
    public void Countdown_waits_and_escape_cancels_and_restores()
    {
        var (capture, host, clock, results) = Rig();
        capture.Start(new ScreenshotSettings(DelaySeconds: 5), results.Add);
        Assert.Equal(CaptureStage.Countdown, capture.Stage);
        Assert.Equal(5, capture.SecondsLeft);
        clock.Advance(2.5);
        capture.Tick();
        Assert.Equal(3, capture.SecondsLeft);
        Assert.Empty(host.HudCalls);

        host.CancelKeyDown = true;
        capture.Tick();
        var r = Assert.Single(results);
        Assert.True(r.Cancelled);
        Assert.Null(r.File);
        Assert.Equal(0, host.Grabs);
        Assert.False(capture.IsActive);
    }

    [Fact]
    public void Escape_held_when_starting_does_not_cancel_but_a_new_press_while_hiding_does()
    {
        var (capture, host, _, results) = Rig();
        host.CancelKeyDown = true;
        capture.Start(new ScreenshotSettings(), results.Add);
        capture.Tick(); // hides the HUD; the held key is ignored
        Assert.Equal([true], host.HudCalls);
        host.CancelKeyDown = false;
        capture.Tick();
        host.CancelKeyDown = true;
        capture.Tick();
        Assert.True(Assert.Single(results).Cancelled);
        Assert.Equal([true, false], host.HudCalls);
    }

    [Fact]
    public void Failure_and_timeout_restore_the_hud()
    {
        var (capture, host, clock, results) = Rig();
        capture.Start(new ScreenshotSettings(), results.Add);
        Ticks(capture, ScreenshotCapture.SettleFrames + 1);
        host.Next.SetException(new InvalidOperationException("The captured frame was black."));
        capture.Tick();
        Assert.Equal("The captured frame was black.", Assert.Single(results).Error);
        Assert.False(host.HudHidden);

        host.Next = new TaskCompletionSource<string>();
        capture.Start(new ScreenshotSettings(), results.Add);
        Ticks(capture, ScreenshotCapture.SettleFrames + 1);
        clock.Advance(ScreenshotCapture.Timeout.TotalSeconds + 1);
        capture.Tick();
        Assert.Contains("timed out", results[1].Error);
        Assert.False(host.HudHidden);
        Assert.Equal(0, host.Sounds);
    }

    [Fact]
    public void Loading_screens_are_waited_out_then_give_up()
    {
        var (capture, host, clock, results) = Rig();
        host.CanCapture = false;
        capture.Start(new ScreenshotSettings(), results.Add);
        capture.Tick();
        Assert.Empty(host.HudCalls);
        Assert.Empty(results);
        clock.Advance(ScreenshotCapture.Timeout.TotalSeconds + 1);
        capture.Tick();
        Assert.Contains("loading", Assert.Single(results).Error);
        Assert.Equal(0, host.Grabs);
    }

    [Fact]
    public void Only_one_capture_at_a_time_and_dispose_restores()
    {
        var (capture, host, _, results) = Rig();
        Assert.True(capture.Start(new ScreenshotSettings(), results.Add));
        Assert.False(capture.Start(new ScreenshotSettings(), results.Add));
        capture.Tick();
        Assert.True(host.HudHidden);
        capture.Dispose();
        Assert.False(host.HudHidden);
        Assert.True(Assert.Single(results).Cancelled);
    }

    [Fact]
    public void Unknown_delays_become_instant()
        => Assert.Equal(0, new ScreenshotSettings(DelaySeconds: 7).Normalised().DelaySeconds);

    [Fact]
    public void Black_frames_are_recognised()
    {
        var black = PixelImage.Tight(64, 36, new byte[64 * 36 * 4]);
        Assert.True(FrameCheck.IsBlank(black));
        var scene = (byte[])black.Pixels.Clone();
        for (var i = 0; i < scene.Length; i += 4)
            scene[i + 1] = 120;
        Assert.False(FrameCheck.IsBlank(PixelImage.Tight(64, 36, scene)));
    }

    [Fact]
    public void Same_look_ignores_what_is_not_part_of_the_outfit()
    {
        const string saved = """{"Equipment":{"Body":{"ItemId":5,"Stain":1,"Apply":true}},"Customize":{"Hairstyle":{"Value":3}}}""";
        const string posed = """{"Equipment":{"Body":{"ItemId":5,"Stain":1,"Apply":false}},"Customize":{"Hairstyle":{"Value":3}},"Parameters":{"x":1}}""";
        const string redyed = """{"Equipment":{"Body":{"ItemId":5,"Stain":9}},"Customize":{"Hairstyle":{"Value":3}}}""";
        var all = LookParts.Equipment | LookParts.Dyes | LookParts.Customization;
        Assert.True(OutfitGallery.SameLook(saved, posed, all));
        Assert.False(OutfitGallery.SameLook(saved, redyed, all));
        Assert.True(OutfitGallery.SameLook(saved, redyed, LookParts.Equipment)); // dyes not part of it
    }
}
