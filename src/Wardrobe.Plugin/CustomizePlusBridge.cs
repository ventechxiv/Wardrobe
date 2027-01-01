using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;

namespace Wardrobe.Plugin;

/// <summary>
/// Customize+ over its IPC (labels and signatures from Customize+ 2.2.1.3, API 6.4: CustomizePlus/Api/CustomizePlusIpc.*.cs, verified
/// against the installed DLL). Local player only (object index 0).
/// Capture: Profile.GetActiveProfileIdOnCharacter → Profile.GetByUniqueId (the profile's enabled templates merged into one bone set, as
/// JSON) plus Profile.GetList / Profile.GetTemplates for names and which templates are ticked. Restore: Profile.EnableTemplateByUniqueId /
/// Profile.DisableTemplateByUniqueId tick the saved templates in the saved profile again (Customize+ saves that like a click in its own
/// window; the profile stays editable). Fallback when the profile or a ticked template is gone: Profile.SetTemporaryProfileOnCharacter with
/// the saved JSON, removed with Profile.DeleteTemporaryProfileOnCharacter. Every call runs on the framework thread and never throws to the
/// caller.
/// </summary>
public sealed class CustomizePlusBridge : IBodyScaleBridge, IDisposable
{
    private const int RequiredBreaking = 6;
    private const ushort LocalPlayer = 0;

    // Customize+ ErrorCode values.
    private const int Success = 0;
    private const int InvalidCharacter = 1;
    private const int ProfileNotFound = 3;
    private const int InvalidArgument = 4;

    private const string Prefix = "CustomizePlus.";

    private readonly IGameThreadDispatcher game;
    private readonly IPluginLog log;
    private readonly ICommandManager commands;
    private readonly ICallGateSubscriber<(int, int)> apiVersion;
    private readonly ICallGateSubscriber<bool> isValid;
    private readonly ICallGateSubscriber<ushort, (int, Guid?)> activeProfile;
    private readonly ICallGateSubscriber<Guid, (int, string?)> profileById;
    private readonly ICallGateSubscriber<IList<(Guid, string, string, List<(string, ushort, byte, ushort)>, int, bool)>> profileList;
    private readonly ICallGateSubscriber<Guid, (int, List<(Guid, string, List<(string, Vector3, Vector3, Vector3, bool, bool, bool, Vector3, bool)>, bool)>?)> templates;
    private readonly ICallGateSubscriber<ushort, string, (int, Guid?)> setTemporary;
    private readonly ICallGateSubscriber<ushort, int> deleteTemporary;
    private readonly ICallGateSubscriber<Guid, int> deleteTemporaryById;
    private readonly ICallGateSubscriber<Guid, Guid, int> enableTemplate;
    private readonly ICallGateSubscriber<Guid, Guid, int> disableTemplate;
    private readonly ICallGateSubscriber<ushort, Guid, object> onUpdate;

    private string status = "Not checked yet.";
    private string? version;
    private string? lastError;
    private readonly PluginStops stops;
    private readonly IClientState client;
    private Guid? temporary; // the profile Wardrobe set (framework thread only)
    private int removedAtLogin;

    public CustomizePlusBridge(IDalamudPluginInterface pi, IGameThreadDispatcher game, IPluginLog log, ICommandManager commands, IClientState client)
    {
        this.game = game;
        this.log = log;
        this.commands = commands;
        this.client = client;
        apiVersion = pi.GetIpcSubscriber<(int, int)>(Prefix + "General.GetApiVersion");
        isValid = pi.GetIpcSubscriber<bool>(Prefix + "General.IsValid");
        activeProfile = pi.GetIpcSubscriber<ushort, (int, Guid?)>(Prefix + "Profile.GetActiveProfileIdOnCharacter");
        profileById = pi.GetIpcSubscriber<Guid, (int, string?)>(Prefix + "Profile.GetByUniqueId");
        profileList = pi.GetIpcSubscriber<IList<(Guid, string, string, List<(string, ushort, byte, ushort)>, int, bool)>>(Prefix + "Profile.GetList");
        templates = pi.GetIpcSubscriber<Guid, (int, List<(Guid, string, List<(string, Vector3, Vector3, Vector3, bool, bool, bool, Vector3, bool)>, bool)>?)>(
            Prefix + "Profile.GetTemplates");
        setTemporary = pi.GetIpcSubscriber<ushort, string, (int, Guid?)>(Prefix + "Profile.SetTemporaryProfileOnCharacter");
        deleteTemporary = pi.GetIpcSubscriber<ushort, int>(Prefix + "Profile.DeleteTemporaryProfileOnCharacter");
        deleteTemporaryById = pi.GetIpcSubscriber<Guid, int>(Prefix + "Profile.DeleteTemporaryProfileByUniqueId");
        enableTemplate = pi.GetIpcSubscriber<Guid, Guid, int>(Prefix + "Profile.EnableTemplateByUniqueId");
        disableTemplate = pi.GetIpcSubscriber<Guid, Guid, int>(Prefix + "Profile.DisableTemplateByUniqueId");
        onUpdate = pi.GetIpcSubscriber<ushort, Guid, object>(Prefix + "Profile.OnUpdate");
        stops = new PluginStops(pi, "CustomizePlus");
        onUpdate.Subscribe(OnProfileUpdate);
        client.Login += OnLogin;
        _ = RefreshAsync();
    }

    public bool IsAvailable { get; private set; }

    public int Session => stops.Count + Volatile.Read(ref removedAtLogin);

    // Customize+ drops a temporary profile by itself some time after its character left, which Wardrobe cannot see. Removing it at every login
    // (it may belong to another character) leaves no doubt: nothing is set until an outfit is worn.
    private void OnLogin()
    {
        if (temporary is not { } id || !deleteTemporaryById.HasFunction)
            return;
        try
        {
            if (deleteTemporaryById.InvokeFunc(id) is var code && code is not (Success or InvalidCharacter or ProfileNotFound))
            {
                Fail($"Customize+ could not remove the temporary profile (code {code}).");
                return;
            }

            temporary = null;
            Interlocked.Increment(ref removedAtLogin);
        }
        catch (Exception e)
        {
            log.Warning(e, "Removing the temporary Customize+ profile failed.");
        }
    }

    public event Action? Changed;

    public IntegrationInfo Info => new("Customize+", IsAvailable, status, version,
        ["Active profile on your character", "Its enabled templates merged into one bone set (scale, position, rotation, child scaling of every bone)",
            "Profile and template names (for display)", "Whether the saved profile was renamed, edited or deleted since"],
        ["Which templates are ticked in the saved profile (ticked and unticked again in your own profile, so it stays editable)",
            "Undo puts the previous ticks back",
            "Fallback when the profile or a ticked template was deleted: the saved bone set as a temporary profile (Customize+ shows the character as locked until it is removed)"],
        ["Templates added to the profile after saving are left as they are",
            "Profiles are not switched on or off, and their character assignments are not changed",
            "Temporary profiles (fallback only) do not survive a Customize+ reload or logging out; wear the outfit again afterwards",
            "Default/other-character profiles are not captured (local player only)"],
        lastError);

    private void OnProfileUpdate(ushort objectIndex, Guid profile)
    {
        if (objectIndex == LocalPlayer)
            Changed?.Invoke();
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        try
        {
            (IsAvailable, status, version) = await game.RunAsync(() =>
            {
                if (!apiVersion.HasFunction)
                    return (false, "Customize+ is not loaded.", (string?)null);
                var (breaking, feature) = apiVersion.InvokeFunc();
                var v = $"{breaking}.{feature}";
                if (breaking != RequiredBreaking)
                    return (false, $"Customize+ API {v} is not supported (Wardrobe needs {RequiredBreaking}.x).", v);
                if (!activeProfile.HasFunction || !profileById.HasFunction || !setTemporary.HasFunction || !deleteTemporary.HasFunction)
                    return (false, "This Customize+ version lacks the profile functions Wardrobe needs.", v);
                if (isValid.HasFunction && !isValid.InvokeFunc())
                    return (false, "Customize+ reports an error state (see its own window).", v);
                return (true, $"Connected (API {v})", v);
            }).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            log.Warning(e, "Customize+ probe failed.");
            (IsAvailable, status) = (false, $"Customize+ check failed: {e.Message}");
        }
    }

    public async Task<(BridgeResult Result, BodyScaleSnapshot? Snapshot)> CaptureAsync(CancellationToken ct = default)
    {
        if (!IsAvailable)
            return (BridgeResult.Fail(status), null);
        try
        {
            return await game.RunAsync(() =>
            {
                var now = DateTimeOffset.Now;
                var (code, id) = activeProfile.InvokeFunc(LocalPlayer);
                if (code == ProfileNotFound || id is null)
                    return (BridgeResult.Success, new BodyScaleSnapshot(ExternalCapture.Nothing, null, null, [], null, 0, null, null, now));
                if (code != Success)
                    return (Fail($"Customize+ could not read your character (code {code})."), (BodyScaleSnapshot?)null);

                var (jsonCode, json) = profileById.InvokeFunc(id.Value);
                if (jsonCode != Success || string.IsNullOrWhiteSpace(json))
                    // The active profile is a temporary one (another plugin's) or vanished: there is no copy to save.
                    return (Fail(jsonCode == ProfileNotFound
                        ? "The active Customize+ profile is a temporary one set by another plugin; it cannot be read."
                        : $"Customize+ could not export the profile (code {jsonCode})."), null);

                var problems = new List<string>();
                var name = TryName(id.Value, problems);
                var list = TryTemplates(id.Value, problems);
                var bones = ExternalAppearanceService.BoneCount(json);
                return (BridgeResult.Success, new BodyScaleSnapshot(problems.Count > 0 ? ExternalCapture.Partial : ExternalCapture.Complete,
                    id, name, list, json, bones, ExternalAppearanceService.Hash(json), problems.Count > 0 ? string.Join(" ", problems) : null, now));
            }).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            log.Warning(e, "Customize+ capture failed.");
            return (Fail($"Customize+ capture failed: {e.Message}"), null);
        }
    }

    private string? TryName(Guid id, List<string> problems)
    {
        try
        {
            return profileList.HasFunction ? profileList.InvokeFunc().FirstOrDefault(p => p.Item1 == id).Item2 : null;
        }
        catch (Exception e)
        {
            problems.Add($"Profile name unavailable ({e.Message}).");
            return null;
        }
    }

    private IReadOnlyList<BodyScaleTemplate> TryTemplates(Guid id, List<string> problems)
    {
        try
        {
            if (!templates.HasFunction)
                return [];
            var (code, list) = templates.InvokeFunc(id);
            return code == Success && list is not null
                ? list.Select(t => new BodyScaleTemplate(t.Item1, t.Item2, t.Item4, t.Item3?.Count ?? 0)).ToList()
                : [];
        }
        catch (Exception e)
        {
            problems.Add($"Template list unavailable ({e.Message}).");
            return [];
        }
    }

    public async Task<(BridgeResult Result, IReadOnlyList<BodyScaleTemplate>? Templates)> GetTemplatesAsync(Guid profile, CancellationToken ct = default)
    {
        if (!IsAvailable)
            return (BridgeResult.Fail(status), null);
        try
        {
            return await game.RunAsync(() =>
            {
                if (!templates.HasFunction)
                    return (BridgeResult.Fail("This Customize+ version cannot list a profile's templates."), (IReadOnlyList<BodyScaleTemplate>?)null);
                var (code, list) = templates.InvokeFunc(profile);
                if (code == ProfileNotFound)
                    return (BridgeResult.Fail("The saved Customize+ profile no longer exists."), null);
                if (code != Success || list is null)
                    return (Fail($"Customize+ could not list the profile's templates (code {code})."), null);
                return (BridgeResult.Success, list.Select(t => new BodyScaleTemplate(t.Item1, t.Item2, t.Item4, t.Item3?.Count ?? 0)).ToList());
            }).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            log.Warning(e, "Customize+ template list failed.");
            return (Fail($"Customize+ template list failed: {e.Message}"), null);
        }
    }

    public async Task<BridgeResult> SetTemplateEnabledAsync(Guid profile, Guid template, bool enabled, CancellationToken ct = default)
    {
        if (!IsAvailable)
            return BridgeResult.Fail(status);
        try
        {
            return await game.RunAsync(() =>
            {
                var gate = enabled ? enableTemplate : disableTemplate;
                if (!gate.HasFunction)
                    return BridgeResult.Fail("This Customize+ version cannot switch templates.");
                var code = gate.InvokeFunc(profile, template);
                return code switch
                {
                    Success => BridgeResult.Success,
                    ProfileNotFound => Fail("The saved Customize+ profile no longer exists."),
                    InvalidArgument => Fail("The template is no longer in that Customize+ profile."),
                    _ => Fail($"Customize+ could not switch the template (code {code})."),
                };
            }).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            log.Warning(e, "Customize+ template switch failed.");
            return Fail($"Customize+ template switch failed: {e.Message}");
        }
    }

    public async Task<Guid?> GetActiveProfileIdAsync(CancellationToken ct = default)
    {
        if (!IsAvailable)
            return null;
        try
        {
            return await game.RunAsync(() =>
            {
                var (code, id) = activeProfile.InvokeFunc(LocalPlayer);
                return code == Success ? id : null;
            }).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<BridgeResult> ApplyAsync(string bonesJson, CancellationToken ct = default)
    {
        if (!IsAvailable)
            return BridgeResult.Fail(status);
        try
        {
            return await game.RunAsync(() =>
            {
                var (code, id) = setTemporary.InvokeFunc(LocalPlayer, bonesJson);
                if (code == Success)
                    temporary = id;
                return code == Success ? BridgeResult.Success : Fail($"Customize+ refused the saved body scaling (code {code}).");
            }).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            log.Warning(e, "Customize+ apply failed.");
            return Fail($"Customize+ apply failed: {e.Message}");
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
            return Fail($"Customize+ clear failed: {e.Message}");
        }
    }

    public BridgeResult ClearNow()
    {
        try
        {
            if (!deleteTemporary.HasFunction)
                return BridgeResult.Fail("Customize+ is not loaded.");
            // By its id where known: that also works while the character is not there (character list). Nothing to remove counts as done.
            var byId = temporary is not null && deleteTemporaryById.HasFunction;
            var code = byId ? deleteTemporaryById.InvokeFunc(temporary!.Value) : deleteTemporary.InvokeFunc(LocalPlayer);
            if (code is not (Success or ProfileNotFound) && !(byId && code == InvalidCharacter))
                return Fail($"Customize+ could not remove the temporary profile (code {code}).");
            temporary = null;
            return BridgeResult.Success;
        }
        catch (Exception e)
        {
            return Fail($"Customize+ clear failed: {e.Message}");
        }
    }

    public async Task<SavedProfileStatus> CompareAsync(BodyScaleSnapshot saved, CancellationToken ct = default)
    {
        if (!IsAvailable || saved.ProfileId is not { } id)
            return SavedProfileStatus.Unknown;
        try
        {
            return await game.RunAsync(() =>
            {
                var (code, json) = profileById.InvokeFunc(id);
                if (code == ProfileNotFound)
                    return SavedProfileStatus.Missing;
                if (code != Success || json is null)
                    return SavedProfileStatus.Unknown;
                if (saved.Hash is { } h && ExternalAppearanceService.Hash(json) != h)
                    return SavedProfileStatus.Modified;
                var name = TryName(id, []);
                return name is not null && saved.ProfileName is not null && name != saved.ProfileName ? SavedProfileStatus.Renamed : SavedProfileStatus.Same;
            }).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return SavedProfileStatus.Unknown;
        }
    }

    public void Open()
    {
        try
        {
            commands.ProcessCommand("/customize");
        }
        catch (Exception e)
        {
            lastError = $"Could not open Customize+: {e.Message}";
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
        client.Login -= OnLogin;
        onUpdate.Unsubscribe(OnProfileUpdate);
    }
}
