using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;

namespace Wardrobe.Plugin;

/// <summary>
/// Simple Heels over its IPC (labels and signatures from Simple Heels' ApiProvider.cs, API 2.5, verified against the installed 0.11.1.14
/// DLL). Local player only (object index 0).
/// Capture: SimpleHeels.GetLocalPlayer — the character data Simple Heels shares for the local player (vertical offset of the heel config
/// matching what is worn, temporary offset, emote offsets), as JSON. Restore: SimpleHeels.RegisterPlayer(0, json) assigns that data to the
/// local player, which Simple Heels uses instead of the user's own configuration (never edited); SimpleHeels.UnregisterPlayer(0) removes it.
/// </summary>
public sealed class SimpleHeelsBridge : IHeelsBridge, IDisposable
{
    private const int RequiredMajor = 2;
    private const int LocalPlayer = 0;

    private readonly IGameThreadDispatcher game;
    private readonly IPluginLog log;
    private readonly ICommandManager commands;
    private readonly ICallGateSubscriber<(int, int)> apiVersion;
    private readonly ICallGateSubscriber<string> getLocalPlayer;
    private readonly ICallGateSubscriber<int, string, object> registerPlayer;
    private readonly ICallGateSubscriber<int, object> unregisterPlayer;
    private readonly ICallGateSubscriber<string, object> localChanged;
    private readonly ICallGateSubscriber<object> ready;

    private string status = "Not checked yet.";
    private string? version;
    private string? lastError;
    private readonly PluginStops stops;

    public SimpleHeelsBridge(IDalamudPluginInterface pi, IGameThreadDispatcher game, IPluginLog log, ICommandManager commands)
    {
        this.game = game;
        this.log = log;
        this.commands = commands;
        apiVersion = pi.GetIpcSubscriber<(int, int)>("SimpleHeels.ApiVersion");
        getLocalPlayer = pi.GetIpcSubscriber<string>("SimpleHeels.GetLocalPlayer");
        registerPlayer = pi.GetIpcSubscriber<int, string, object>("SimpleHeels.RegisterPlayer");
        unregisterPlayer = pi.GetIpcSubscriber<int, object>("SimpleHeels.UnregisterPlayer");
        localChanged = pi.GetIpcSubscriber<string, object>("SimpleHeels.LocalChanged");
        ready = pi.GetIpcSubscriber<object>("SimpleHeels.Ready");
        stops = new PluginStops(pi, "SimpleHeels");
        localChanged.Subscribe(OnLocalChanged);
        ready.Subscribe(OnReady);
        _ = RefreshAsync();
    }

    public bool IsAvailable { get; private set; }

    public int Session => stops.Count;

    public event Action? Changed;

    public IntegrationInfo Info => new("Simple Heels", IsAvailable, status, version,
        ["Effective vertical offset of the heel config matching what you wear", "Temporary offset (position, rotation, pitch/roll) when one is set",
            "Emote offsets of your character config"],
        ["The saved data assigned to your character (your own Simple Heels configuration is not changed)",
            "A saved zero offset as \"no offset\"", "Removing the assignment again (your own configuration applies)"],
        ["Whether your character config is switched off is not reported; it reads as no offset",
            "Per-item heel configs are saved as the one effective offset for what was worn",
            "Offsets built into footwear models are not reported separately",
            "Sitting/sleeping offsets and global settings are not part of the shared data and stay as they are"],
        lastError);

    private void OnLocalChanged(string _) => Changed?.Invoke();

    private void OnReady()
    {
        _ = RefreshAsync();
        Changed?.Invoke();
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        try
        {
            (IsAvailable, status, version) = await game.RunAsync(() =>
            {
                if (!apiVersion.HasFunction)
                    return (false, "Simple Heels is not loaded.", (string?)null);
                var (major, minor) = apiVersion.InvokeFunc();
                var v = $"{major}.{minor}";
                if (major != RequiredMajor)
                    return (false, $"Simple Heels API {v} is not supported (Wardrobe needs {RequiredMajor}.x).", v);
                if (!getLocalPlayer.HasFunction || !registerPlayer.HasAction || !unregisterPlayer.HasAction)
                    return (false, "This Simple Heels version lacks the functions Wardrobe needs.", v);
                return (true, $"Connected (API {v})", v);
            }).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            log.Warning(e, "Simple Heels probe failed.");
            (IsAvailable, status) = (false, $"Simple Heels check failed: {e.Message}");
        }
    }

    public async Task<(BridgeResult Result, HeelsSnapshot? Snapshot)> CaptureAsync(CancellationToken ct = default)
    {
        if (!IsAvailable)
            return (BridgeResult.Fail(status), null);
        try
        {
            var json = await game.RunAsync(() => getLocalPlayer.InvokeFunc()).ConfigureAwait(false);
            // Empty only when there is no local player.
            if (string.IsNullOrEmpty(json))
                return (Fail("Simple Heels reported no character (are you logged in?)."), null);
            return (BridgeResult.Success, ExternalAppearanceService.HeelsFromJson(json, DateTimeOffset.Now));
        }
        catch (Exception e)
        {
            log.Warning(e, "Simple Heels capture failed.");
            return (Fail($"Simple Heels capture failed: {e.Message}"), null);
        }
    }

    public async Task<BridgeResult> ApplyAsync(string json, CancellationToken ct = default)
    {
        if (!IsAvailable)
            return BridgeResult.Fail(status);
        try
        {
            await game.RunAsync(() => registerPlayer.InvokeAction(LocalPlayer, json)).ConfigureAwait(false);
            return BridgeResult.Success;
        }
        catch (Exception e)
        {
            log.Warning(e, "Simple Heels apply failed.");
            return Fail($"Simple Heels apply failed: {e.Message}");
        }
    }

    public async Task<BridgeResult> ClearAsync(CancellationToken ct = default)
    {
        try
        {
            return await game.RunAsync(ClearNow).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            return Fail($"Simple Heels clear failed: {e.Message}");
        }
    }

    public BridgeResult ClearNow()
    {
        try
        {
            if (!unregisterPlayer.HasAction)
                return BridgeResult.Fail("Simple Heels is not loaded.");
            unregisterPlayer.InvokeAction(LocalPlayer);
            return BridgeResult.Success;
        }
        catch (Exception e)
        {
            return Fail($"Simple Heels clear failed: {e.Message}");
        }
    }

    public void Open()
    {
        try
        {
            commands.ProcessCommand("/heels");
        }
        catch (Exception e)
        {
            lastError = $"Could not open Simple Heels: {e.Message}";
        }
    }

    private BridgeResult Fail(string error)
    {
        lastError = error;
        return BridgeResult.Fail(error);
    }

    public void Dispose()
    {
        stops.Dispose();
        localChanged.Unsubscribe(OnLocalChanged);
        ready.Unsubscribe(OnReady);
    }
}
