using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using Glamourer.Api.IpcSubscribers;
using Newtonsoft.Json.Linq;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;

namespace Wardrobe.Integrations.Glamourer;

/// <summary>
/// Glamourer over its IPC (Glamourer.Api 2.8.2, MIT; signatures in docs/API_COMPATIBILITY.md). Local player only
/// (object index 0), no lock key. Every call runs on the framework thread and never throws to the caller.
/// </summary>
public sealed class GlamourerBridge : IGlamourerBridge, IDisposable
{
    /// <summary>Once | Equipment | Customization: apply without forcing automation and without locking the state.</summary>
    private const ApplyFlag NoLock = ApplyFlag.Once | ApplyFlag.Equipment | ApplyFlag.Customization;

    private readonly IDalamudPluginInterface pi;
    private readonly IGameThreadDispatcher game;
    private readonly IPluginLog log;
    private readonly ApiVersion apiVersion;
    private readonly GetDesignListExtended getDesigns;
    private readonly GetStateBase64 getState;
    private readonly ApplyDesign applyDesign;
    private readonly ApplyState applyState;
    private readonly SetItem setItem;
    private readonly GetDesignJObject getDesignJson;
    private readonly GetState getStateJson;
    private readonly IObjectTable objects;
    private readonly IDisposable finalized;

    public GlamourerBridge(IDalamudPluginInterface pi, IGameThreadDispatcher game, IPluginLog log, IObjectTable objects)
    {
        this.pi = pi;
        this.game = game;
        this.log = log;
        apiVersion = new ApiVersion(pi);
        getDesigns = new GetDesignListExtended(pi);
        getState = new GetStateBase64(pi);
        applyDesign = new ApplyDesign(pi);
        applyState = new ApplyState(pi);
        setItem = new SetItem(pi);
        getDesignJson = new GetDesignJObject(pi);
        getStateJson = new GetState(pi);
        this.objects = objects;
        // Glamourer.Api 2.8.2: StateFinalized.Subscriber(pi, Action<nint, StateFinalizationType>) → EventSubscriber (disposable).
        finalized = StateFinalized.Subscriber(pi, OnStateFinalized);
    }

    public bool IsAvailable { get; private set; }
    public string Status { get; private set; } = "Not checked yet.";

    public event Action? AutomationReapplied;

    /// <summary>Raised on the framework thread by Glamourer. Only its automation re-applying or reverting the local player counts.</summary>
    private void OnStateFinalized(nint address, StateFinalizationType type)
    {
        if (type is not (StateFinalizationType.ReapplyAutomation or StateFinalizationType.RevertAutomation))
            return;
        try
        {
            if (address != nint.Zero && objects.LocalPlayer is { } me && me.Address == address)
                AutomationReapplied?.Invoke();
        }
        catch (Exception e)
        {
            log.Warning(e, "Handling Glamourer's StateFinalized failed.");
        }
    }

    public void Dispose() => finalized.Dispose();

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        try
        {
            (IsAvailable, Status) = await game.RunAsync(() =>
            {
                string[] needed = [ApiVersion.Label, GetDesignListExtended.Label, GetStateBase64.Label, ApplyDesign.Label, ApplyState.Label];
                var missing = needed.Where(l => !Has(l)).ToList();
                if (missing.Count == needed.Length)
                    return (false, "Glamourer is not loaded.");
                if (missing.Count > 0)
                    return (false, $"This Glamourer version lacks: {string.Join(", ", missing)}.");
                var (major, minor) = apiVersion.Invoke();
                return (true, $"Connected (API {major}.{minor})");
            }).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            log.Warning(e, "Glamourer probe failed.");
            (IsAvailable, Status) = (false, $"Glamourer check failed: {e.Message}");
        }
    }

    public async Task<IReadOnlyList<GlamourerDesign>> GetDesignsAsync(CancellationToken ct = default)
    {
        if (!IsAvailable)
            return [];
        try
        {
            return await game.RunAsync(() => getDesigns.Invoke()
                .Select(kv => new GlamourerDesign(kv.Key, kv.Value.DisplayName, string.IsNullOrEmpty(kv.Value.FullPath) ? null : kv.Value.FullPath))
                .OrderBy(d => d.Path ?? d.Name, StringComparer.OrdinalIgnoreCase)
                .ToList()).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            log.Warning(e, "Glamourer design list failed.");
            return [];
        }
    }

    public async Task<(BridgeResult Result, string? State)> GetPlayerStateAsync(CancellationToken ct = default)
    {
        if (!IsAvailable)
            return (BridgeResult.Fail(Status), null);
        try
        {
            var (ec, state) = await game.RunAsync(() => getState.Invoke(0)).ConfigureAwait(false);
            return ec == GlamourerApiEc.Success && state is not null
                ? (BridgeResult.Success, state)
                : (BridgeResult.Fail($"Glamourer could not read your current look ({ec})."), null);
        }
        catch (Exception e)
        {
            return (BridgeResult.Fail(e.Message), null);
        }
    }

    public Task<BridgeResult> ApplyDesignToPlayerAsync(Guid design, CancellationToken ct = default)
        => Call(() => applyDesign.Invoke(design, 0, 0, NoLock), "apply the design");

    public Task<BridgeResult> ApplyPlayerStateAsync(string state, CancellationToken ct = default)
        => Call(() => applyState.Invoke(state, 0, 0, NoLock), "restore your previous look");

    public async Task<(BridgeResult Result, string? Json)> GetPlayerStateJsonAsync(CancellationToken ct = default)
    {
        if (!IsAvailable)
            await RefreshAsync(ct).ConfigureAwait(false);
        if (!IsAvailable)
            return (BridgeResult.Fail(Status), null);
        try
        {
            var (ec, state) = await game.RunAsync(() => getStateJson.Invoke(0)).ConfigureAwait(false);
            return ec == GlamourerApiEc.Success && state is not null
                ? (BridgeResult.Success, state.ToString(Newtonsoft.Json.Formatting.None))
                : (BridgeResult.Fail($"Glamourer could not read your current look ({ec})."), null);
        }
        catch (Exception e)
        {
            log.Warning(e, "Reading the Glamourer state failed.");
            return (BridgeResult.Fail(e.Message), null);
        }
    }

    /// <summary>
    /// <c>ApplyState(object, 0, 0, flags)</c> accepts a Newtonsoft <c>JObject</c> (Glamourer.Api 2.8.2 docs). Glamourer reads the
    /// per-part <c>Apply</c>/<c>ApplyStain</c> flags and the <c>Materials</c> block from it, so parts switched off there are left as they are.
    /// </summary>
    public async Task<BridgeResult> ApplyPlayerStateJsonAsync(string json, CancellationToken ct = default)
    {
        if (!IsAvailable)
            await RefreshAsync(ct).ConfigureAwait(false);
        JObject state;
        try
        {
            state = JObject.Parse(json);
        }
        catch (Exception e)
        {
            return BridgeResult.Fail($"The saved look could not be read: {e.Message}");
        }

        return await Call(() => applyState.Invoke(state, 0, 0, NoLock), "apply the saved look").ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the slot's current dyes and passes them along: <c>SetItem</c> always sets dyes, so an empty list would clear them.
    /// </summary>
    public async Task<BridgeResult> SetItemAsync(GearSlot slot, ulong itemId, CancellationToken ct = default)
    {
        if (!IsAvailable)
            await RefreshAsync(ct).ConfigureAwait(false);

        // Keep the slot's current dyes (Glamourer's state "Equipment.<Slot>.Stain/Stain2").
        var (_, worn) = await GetWornAsync(ct).ConfigureAwait(false);
        return await SetItemAsync(slot, itemId, worn.FirstOrDefault(w => w.Slot == slot)?.Stains ?? [], ct).ConfigureAwait(false);
    }

    /// <summary><c>SetItem(objectIndex 0, slot, itemId, stains, key 0, Once)</c> (Glamourer.Api 2.8.2).</summary>
    public async Task<BridgeResult> SetItemAsync(GearSlot slot, ulong itemId, IReadOnlyList<byte> stains, CancellationToken ct = default)
    {
        if (!IsAvailable)
            await RefreshAsync(ct).ConfigureAwait(false);
        if (!Has(SetItem.Label))
            return BridgeResult.Fail("This Glamourer version cannot set single items.");
        var result = await Call(() => setItem.Invoke(0, (ApiEquipSlot)(byte)slot, itemId, stains.ToList(), 0, ApplyFlag.Once), "put the item on")
            .ConfigureAwait(false);
        log.Information("Glamourer SetItem {Slot} {Item} (dyes {Stains}): {Result}", slot, itemId, string.Join(",", stains), result.Ok ? "ok" : result.Error ?? "failed");
        return result;
    }

    public async Task<(BridgeResult Result, IReadOnlyList<GlamourerDesignMod> Mods)> GetDesignModsAsync(Guid design, CancellationToken ct = default)
    {
        if (!IsAvailable)
            return (BridgeResult.Fail(Status), []);
        try
        {
            var json = await game.RunAsync(() => getDesignJson.Invoke(design)).ConfigureAwait(false);
            return json is null
                ? (BridgeResult.Fail("Glamourer did not return the design."), [])
                : (BridgeResult.Success, GlamourerFormat.DesignMods(json.ToString(Newtonsoft.Json.Formatting.None)));
        }
        catch (Exception e)
        {
            log.Warning(e, "Reading Glamourer design {Design} failed.", design);
            return (BridgeResult.Fail(e.Message), []);
        }
    }

    public async Task<(BridgeResult Result, IReadOnlyList<WornItem> Items)> GetWornAsync(CancellationToken ct = default)
    {
        if (!IsAvailable)
            await RefreshAsync(ct).ConfigureAwait(false);
        if (!IsAvailable)
            return (BridgeResult.Fail(Status), []);
        try
        {
            var (ec, state) = await game.RunAsync(() => getStateJson.Invoke(0)).ConfigureAwait(false);
            return ec == GlamourerApiEc.Success && state is not null
                ? (BridgeResult.Success, GlamourerFormat.Worn(state.ToString(Newtonsoft.Json.Formatting.None)))
                : (BridgeResult.Fail($"Glamourer could not read your current look ({ec})."), []);
        }
        catch (Exception e)
        {
            log.Warning(e, "Reading the Glamourer state failed.");
            return (BridgeResult.Fail(e.Message), []);
        }
    }

    private async Task<BridgeResult> Call(Func<GlamourerApiEc> call, string what)
    {
        if (!IsAvailable)
            return BridgeResult.Fail(Status);
        try
        {
            var ec = await game.RunAsync(call).ConfigureAwait(false);
            return ec is GlamourerApiEc.Success or GlamourerApiEc.NothingDone
                ? BridgeResult.Success
                : BridgeResult.Fail($"Glamourer could not {what} ({ec}).");
        }
        catch (Exception e)
        {
            log.Warning(e, "Glamourer call failed.");
            return BridgeResult.Fail(e.Message);
        }
    }

    private bool Has(string label)
    {
        try
        {
            var gate = pi.GetIpcSubscriber<object>(label);
            return gate.HasFunction || gate.HasAction;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
