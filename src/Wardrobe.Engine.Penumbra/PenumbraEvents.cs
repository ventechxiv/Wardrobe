using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;
using Wardrobe.Contracts.Engine;
using PenumbraIpc = Penumbra.Api.IpcSubscribers;

namespace Wardrobe.Engine.Penumbra;

/// <summary>
/// Subscribes to Penumbra's IPC events using Dalamud's raw call gates (labels and argument
/// types from Penumbra.Api 5.19.2). Lets Wardrobe notice changes made directly in Penumbra.
/// </summary>
internal sealed class PenumbraEvents : IDisposable
{
    private readonly IPluginLog log;
    private readonly Action<ModChange> onChange;
    private readonly Action<bool> onLifecycle;

    private readonly ICallGateSubscriber<object> initialized;
    private readonly ICallGateSubscriber<object> disposed;
    private readonly ICallGateSubscriber<string, object> modAdded;
    private readonly ICallGateSubscriber<string, object> modDeleted;
    private readonly ICallGateSubscriber<string, string, object> modMoved;
    private readonly ICallGateSubscriber<ModSettingChange, Guid, string, bool, object> settingChanged;
    private readonly ICallGateSubscriber<bool, object> enabledChanged;
    private readonly ICallGateSubscriber<string, bool, object> directoryChanged;
    private readonly Action onDirectory;

    public PenumbraEvents(IDalamudPluginInterface pi, IPluginLog log, Action<ModChange> onChange, Action<bool> onLifecycle, Action onDirectory)
    {
        this.log = log;
        this.onChange = onChange;
        this.onLifecycle = onLifecycle;
        this.onDirectory = onDirectory;

        initialized = pi.GetIpcSubscriber<object>(PenumbraIpc.Initialized.Label);
        disposed = pi.GetIpcSubscriber<object>(PenumbraIpc.Disposed.Label);
        modAdded = pi.GetIpcSubscriber<string, object>(PenumbraIpc.ModAdded.Label);
        modDeleted = pi.GetIpcSubscriber<string, object>(PenumbraIpc.ModDeleted.Label);
        modMoved = pi.GetIpcSubscriber<string, string, object>(PenumbraIpc.ModMoved.Label);
        settingChanged = pi.GetIpcSubscriber<ModSettingChange, Guid, string, bool, object>(PenumbraIpc.ModSettingChanged.Label);
        enabledChanged = pi.GetIpcSubscriber<bool, object>(PenumbraIpc.EnabledChange.Label);
        directoryChanged = pi.GetIpcSubscriber<string, bool, object>(PenumbraIpc.ModDirectoryChanged.Label);

        initialized.Subscribe(OnInitialized);
        disposed.Subscribe(OnDisposed);
        modAdded.Subscribe(OnModAdded);
        modDeleted.Subscribe(OnModDeleted);
        modMoved.Subscribe(OnModMoved);
        settingChanged.Subscribe(OnSettingChanged);
        enabledChanged.Subscribe(OnEnabledChanged);
        directoryChanged.Subscribe(OnDirectoryChanged);
    }

    private void OnInitialized() => Safe(() => onLifecycle(true));
    private void OnDirectoryChanged(string path, bool valid) => Safe(onDirectory);
    private void OnDisposed() => Safe(() => onLifecycle(false));
    private void OnModAdded(string dir) => Raise(new ModChange(ModChangeKind.Added, new ModId(dir), null));
    private void OnModDeleted(string dir) => Raise(new ModChange(ModChangeKind.Deleted, new ModId(dir), null));
    private void OnModMoved(string from, string to) => Raise(new ModChange(ModChangeKind.Moved, new ModId(to), null, from));
    private void OnEnabledChanged(bool enabled) => Raise(new ModChange(ModChangeKind.EngineStateChanged, null, null, enabled ? "enabled" : "disabled"));

    private void OnSettingChanged(ModSettingChange type, Guid collection, string dir, bool inherited)
        => Raise(new ModChange(ModChangeKind.SettingsChanged,
            string.IsNullOrEmpty(dir) ? null : new ModId(dir),
            new CollectionId(collection),
            type.ToString()));

    private void Raise(ModChange change) => Safe(() => onChange(change));

    private void Safe(Action a)
    {
        try { a(); }
        catch (Exception ex) { log.Error(ex, "Error handling a Penumbra event."); }
    }

    public void Dispose()
    {
        initialized.Unsubscribe(OnInitialized);
        disposed.Unsubscribe(OnDisposed);
        modAdded.Unsubscribe(OnModAdded);
        modDeleted.Unsubscribe(OnModDeleted);
        modMoved.Unsubscribe(OnModMoved);
        settingChanged.Unsubscribe(OnSettingChanged);
        enabledChanged.Unsubscribe(OnEnabledChanged);
        directoryChanged.Unsubscribe(OnDirectoryChanged);
    }
}
