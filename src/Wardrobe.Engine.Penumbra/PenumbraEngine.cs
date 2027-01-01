using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;
using Wardrobe.Contracts.Engine;
using Wardrobe.Core.Engine;
using Wardrobe.Core.Formats.Penumbra;

namespace Wardrobe.Engine.Penumbra;

/// <summary>
/// Production backend: Penumbra performs resource loading, Wardrobe talks to it through its
/// supported IPC only. Data IPC does not expose (metadata, collection inheritance) is read
/// read-only from Penumbra's files. Nothing here writes to Penumbra's files.
/// </summary>
public sealed partial class PenumbraEngine
    : IModEngine, IModCatalog, IModSettingsService, ICollectionService, IResourceResolver, IRedrawService, ITemporaryModService
{
    public const int RequiredBreakingVersion = 5;

    private readonly IDalamudPluginInterface pi;
    private readonly IGameThreadDispatcher game;
    private readonly IPluginLog log;
    private readonly PenumbraEvents events;

    // Typed subscribers from Penumbra.Api (signatures verified against Penumbra.Api 5.19.2 source).
    private readonly ApiVersion apiVersion;
    private readonly GetModDirectory getModDirectory;
    private readonly GetEnabledState getEnabledState;
    private readonly GetModList getModList;
    private readonly GetModPath getModPath;
    private readonly InstallMod installMod;
    private readonly DeleteMod deleteMod;
    private readonly ReloadMod reloadMod;
    private readonly GetAvailableModSettings getAvailableModSettings;
    private readonly GetCurrentModSettings getCurrentModSettings;
    private readonly GetAllModSettings getAllModSettings;
    private readonly TrySetMod trySetMod;
    private readonly TrySetModPriority trySetModPriority;
    private readonly TrySetModSettings trySetModSettings;
    private readonly TryInheritMod tryInheritMod;
    private readonly GetCollections getCollections;
    private readonly GetCollection getCollection;
    private readonly GetCollectionForObject getCollectionForObject;
    private readonly ResolvePath resolvePath;
    private readonly GetChangedItems getChangedItems;
    private readonly RedrawObject redrawObject;
    private readonly RedrawAll redrawAll;
    private readonly RedrawCollectionMembers redrawCollectionMembers;
    private readonly AddTemporaryMod addTemporaryMod;
    private readonly RemoveTemporaryMod removeTemporaryMod;

    private volatile EngineHealth health = new(EngineHealthState.NotInitialized, "Not initialised.", null);
    private volatile EngineCapabilitySet capabilities = EngineCapabilitySet.None("Not initialised.");
    private string? modRoot;

    public PenumbraEngine(IDalamudPluginInterface pi, IGameThreadDispatcher game, IPluginLog log)
    {
        this.pi = pi;
        this.game = game;
        this.log = log;

        apiVersion = new ApiVersion(pi);
        getModDirectory = new GetModDirectory(pi);
        getEnabledState = new GetEnabledState(pi);
        getModList = new GetModList(pi);
        getModPath = new GetModPath(pi);
        installMod = new InstallMod(pi);
        deleteMod = new DeleteMod(pi);
        reloadMod = new ReloadMod(pi);
        getAvailableModSettings = new GetAvailableModSettings(pi);
        getCurrentModSettings = new GetCurrentModSettings(pi);
        getAllModSettings = new GetAllModSettings(pi);
        trySetMod = new TrySetMod(pi);
        trySetModPriority = new TrySetModPriority(pi);
        trySetModSettings = new TrySetModSettings(pi);
        tryInheritMod = new TryInheritMod(pi);
        getCollections = new GetCollections(pi);
        getCollection = new GetCollection(pi);
        getCollectionForObject = new GetCollectionForObject(pi);
        resolvePath = new ResolvePath(pi);
        getChangedItems = new GetChangedItems(pi);
        redrawObject = new RedrawObject(pi);
        redrawAll = new RedrawAll(pi);
        redrawCollectionMembers = new RedrawCollectionMembers(pi);
        addTemporaryMod = new AddTemporaryMod(pi);
        removeTemporaryMod = new RemoveTemporaryMod(pi);

        events = new PenumbraEvents(pi, log, change => Changed?.Invoke(change), OnPenumbraLifecycle, OnModDirectoryChanged);
    }

    public string Id => "penumbra";
    public string DisplayName => "Penumbra";
    public EngineKind Kind => EngineKind.Penumbra;
    public EngineCapabilitySet Capabilities => capabilities;
    public EngineHealth GetHealth() => health;

    public IModCatalog Mods => this;
    public IModSettingsService Settings => this;
    public ICollectionService Collections => this;
    public IResourceResolver Resolver => this;
    public IRedrawService Redraw => this;
    public ITemporaryModService TemporaryMods => this;

    public event Action<ModChange>? Changed;
    public event Action<EngineHealth>? HealthChanged;

    public async Task<EngineHealth> InitializeAsync(CancellationToken ct = default)
    {
        var (newHealth, newCaps, root) = await game.RunAsync(Probe).ConfigureAwait(false);
        modRoot = root;
        UpdateMetaWatcher(root);
        capabilities = newCaps;
        SetHealth(newHealth);
        return newHealth;
    }

    private readonly object watcherGate = new();
    private ModMetaWatcher? metaWatcher;

    /// <summary>
    /// Penumbra has no IPC event for name/metadata edits, so watch meta.json files (read-only).
    /// Folder renames still come through Penumbra's ModMoved event.
    /// </summary>
    private void UpdateMetaWatcher(string? root)
    {
        lock (watcherGate)
        {
            var wanted = root is not null && Directory.Exists(root) ? Path.GetFullPath(root) : null;
            if (string.Equals(metaWatcher?.Root, wanted, StringComparison.OrdinalIgnoreCase))
                return; // same root already watched, or nothing to watch and nothing running

            metaWatcher?.Dispose();
            metaWatcher = null;
            if (wanted is null)
                return;

            try
            {
                metaWatcher = new ModMetaWatcher(wanted,
                    id => Changed?.Invoke(new ModChange(ModChangeKind.MetadataChanged, id, null)),
                    ex => log.Warning(ex, "Mod metadata watcher error; restarted."));
            }
            catch (Exception ex)
            {
                log.Warning(ex, "Could not watch {Root} for metadata changes; name edits made in Penumbra need a manual rescan.", wanted);
            }
        }
    }

    /// <summary>Runs on the framework thread.</summary>
    private (EngineHealth, EngineCapabilitySet, string?) Probe()
    {
        (int Breaking, int Features) version;
        try
        {
            version = apiVersion.Invoke();
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Penumbra ApiVersion not available.");
            const string reason = "Penumbra is not installed or not loaded.";
            return (new EngineHealth(EngineHealthState.Unavailable, reason, null), EngineCapabilitySet.None(reason), null);
        }

        var versionText = $"API {version.Breaking}.{version.Features}";
        if (version.Breaking != RequiredBreakingVersion)
        {
            var reason = $"Penumbra {versionText} is not compatible; Wardrobe requires API {RequiredBreakingVersion}.x.";
            return (new EngineHealth(EngineHealthState.Unavailable, reason, versionText), EngineCapabilitySet.None(reason), null);
        }

        string? root = null;
        try
        {
            root = getModDirectory.Invoke();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Could not read Penumbra mod directory.");
        }

        var enabled = TryCall(() => getEnabledState.Invoke(), true);
        var caps = BuildCapabilities(root);
        var missing = caps.All().Count(c => c.State.Level == CapabilityLevel.Unsupported);
        var state = !enabled ? EngineHealthState.Degraded : EngineHealthState.Ready;
        var summary = enabled
            ? $"Connected ({versionText}). {missing} capabilities unavailable."
            : $"Connected ({versionText}), but mods are globally disabled in Penumbra.";
        return (new EngineHealth(state, summary, versionText), caps, string.IsNullOrWhiteSpace(root) ? null : root);
    }

    private EngineCapabilitySet BuildCapabilities(string? root)
    {
        const string old = "Not provided by the installed Penumbra version.";
        var hasRoot = !string.IsNullOrWhiteSpace(root) && Directory.Exists(root);

        return new EngineCapabilitySetBuilder()
            .When(EngineCapability.EnumerateMods, Has(GetModList.Label), old)
            .When(EngineCapability.ReadModOrganization, Has(GetModList.Label) && Has(GetModPath.Label), old)
            .When(EngineCapability.ReadModOptions, Has(GetAvailableModSettings.Label), old)
            .When(EngineCapability.ImportPackage, Has(InstallMod.Label), old)
            .When(EngineCapability.DeleteMod, Has(DeleteMod.Label), old)
            .When(EngineCapability.ReloadMod, Has(ReloadMod.Label), old)
            .When(EngineCapability.ReadModSettings, Has(GetCurrentModSettings.Label) && Has(GetAllModSettings.Label), old)
            .When(EngineCapability.SetModEnabled, Has(TrySetMod.Label), old)
            .When(EngineCapability.SetModPriority, Has(TrySetModPriority.Label), old)
            .When(EngineCapability.SetModOptions, Has(TrySetModSettings.Label), old)
            .When(EngineCapability.SetModInheritance, Has(TryInheritMod.Label), old)
            .When(EngineCapability.ListCollections, Has(GetCollections.Label), old)
            .When(EngineCapability.ReadCollectionAssignments, Has(GetCollection.Label) && Has(GetCollectionForObject.Label), old)
            .When(EngineCapability.ResolvePath, Has(ResolvePath.Label), old)
            .When(EngineCapability.ReadChangedItems, Has(GetChangedItems.Label), old)
            .When(EngineCapability.Redraw, Has(RedrawObject.Label), old)
            .When(EngineCapability.TemporaryMods, Has(AddTemporaryMod.Label) && Has(RemoveTemporaryMod.Label), old)
            .When(EngineCapability.OpenModInUi, Has(OpenMainWindow.Label), old)
            .When(EngineCapability.ReadLoadedResources, Has(GetPlayerResourcePaths.Label), old)
            .Supported(EngineCapability.ChangeNotifications)
            .Degraded(EngineCapability.LiveResourceRedirection, "Performed by Penumbra, not by Wardrobe.")
            .Apply(b => hasRoot
                ? b.Degraded(EngineCapability.ReadModMetadata, "Read from each mod's meta.json (not exposed by IPC).")
                   .Degraded(EngineCapability.ReadModContents, "Read from each mod's meta.json (not exposed by IPC).")
                : b.Unsupported(EngineCapability.ReadModMetadata, "Penumbra's mod directory is unknown.")
                   .Unsupported(EngineCapability.ReadModContents, "Penumbra's mod directory is unknown."))
            .Apply(b => File.Exists(PenumbraModDataPath)
                ? b.Degraded(EngineCapability.ReadModLocalData, "Read from a copy of Penumbra's mod_data.db (not exposed by IPC).")
                : b.Unsupported(EngineCapability.ReadModLocalData, "Penumbra's mod_data.db was not found."))
            .Apply(b => Directory.Exists(PenumbraCollectionsDirectory)
                ? b.Degraded(EngineCapability.ReadCollectionInheritance, "Read from Penumbra's collection files (not exposed by IPC).")
                : b.Unsupported(EngineCapability.ReadCollectionInheritance, "Penumbra's collection folder was not found."))
            .Unsupported(EngineCapability.AssignCollection, "Not implemented in Wardrobe yet (IPC exists).")
            .Unsupported(EngineCapability.ReverseResolvePath, "Not implemented in Wardrobe yet (IPC exists).")
            .Unsupported(EngineCapability.ReadMetaManipulations, "Not implemented in Wardrobe yet (IPC exists).")
            .Unsupported(EngineCapability.ModifyCollectionInheritance, "Penumbra IPC has no API for this. Change it in Penumbra.")
            .Unsupported(EngineCapability.CreateCollection, "Penumbra IPC has no API for this. Create collections in Penumbra.")
            .Degraded(EngineCapability.DetectConflicts, "Computed by Wardrobe from each mod's files and priorities; results checked with ResolvePath.")
            .Build();
    }

    /// <summary>Penumbra's local mod data (LiteDB). Only ever read through a copy.</summary>
    private string PenumbraModDataPath
        => Path.Combine(pi.ConfigDirectory.Parent?.FullName ?? string.Empty, "Penumbra", PenumbraLocalDataReader.FileName);

    /// <summary>Penumbra's config folder sits next to ours: pluginConfigs/Penumbra.</summary>
    private string PenumbraCollectionsDirectory
        => Path.Combine(pi.ConfigDirectory.Parent?.FullName ?? string.Empty, "Penumbra", "collections");

    private bool Has(string label)
    {
        try
        {
            // Keyed by label; the generic arguments are irrelevant for the check.
            // Penumbra registers some IPC as actions (e.g. RedrawObject), others as functions.
            var gate = pi.GetIpcSubscriber<object>(label);
            return gate.HasFunction || gate.HasAction;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "IPC probe failed for {Label}", label);
            return false;
        }
    }

    private void OnPenumbraLifecycle(bool loaded)
    {
        if (!loaded)
        {
            const string reason = "Penumbra was unloaded.";
            UpdateMetaWatcher(null);
            capabilities = EngineCapabilitySet.None(reason);
            SetHealth(new EngineHealth(EngineHealthState.Unavailable, reason, null));
            return;
        }

        _ = InitializeAsync().ContinueWith(t =>
        {
            if (t.Exception is not null)
                log.Error(t.Exception, "Re-initialising Penumbra engine failed.");
        }, TaskScheduler.Default);
    }

    /// <summary>Another Root Directory was chosen in Penumbra: use it, then have every mod read again.</summary>
    private void OnModDirectoryChanged()
        => _ = InitializeAsync().ContinueWith(t =>
        {
            if (t.Exception is not null)
                log.Error(t.Exception, "Following Penumbra's new mod folder failed.");
            else
                Changed?.Invoke(new ModChange(ModChangeKind.LibraryMoved, null, null));
        }, TaskScheduler.Default);

    private void SetHealth(EngineHealth newHealth)
    {
        health = newHealth;
        HealthChanged?.Invoke(newHealth);
    }

    private static T TryCall<T>(Func<T> f, T fallback)
    {
        try { return f(); }
        catch { return fallback; }
    }

    internal static EngineResult Map(PenumbraApiEc ec, string context) => ec switch
    {
        PenumbraApiEc.Success => EngineResult.Ok(),
        PenumbraApiEc.NothingChanged => EngineResult.Unchanged(),
        PenumbraApiEc.ModMissing => EngineResult.Fail(EngineStatus.NotFound, $"{context}: mod not found in Penumbra."),
        PenumbraApiEc.CollectionMissing => EngineResult.Fail(EngineStatus.NotFound, $"{context}: collection not found in Penumbra."),
        PenumbraApiEc.OptionGroupMissing or PenumbraApiEc.OptionMissing => EngineResult.Fail(EngineStatus.NotFound, $"{context}: option not found."),
        PenumbraApiEc.InvalidArgument or PenumbraApiEc.InvalidGamePath => EngineResult.Fail(EngineStatus.InvalidArgument, $"{context}: {ec}."),
        PenumbraApiEc.SystemDisposed => EngineResult.Unavailable("Penumbra is shutting down."),
        _ => EngineResult.Fail(EngineStatus.Failed, $"{context}: Penumbra returned {ec}."),
    };

    /// <summary>Guards + framework-thread marshalling + exception mapping for every IPC call.</summary>
    private async Task<EngineResult<T>> Call<T>(EngineCapability capability, Func<EngineResult<T>> body)
    {
        if (EngineGuard.Check<T>(this, capability) is { } blocked)
            return blocked;
        try
        {
            return await game.RunAsync(body).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Penumbra IPC call for {Capability} failed.", capability);
            return EngineResult<T>.Fail(EngineStatus.Failed, ex.Message);
        }
    }

    private async Task<EngineResult> Call(EngineCapability capability, Func<EngineResult> body)
    {
        if (EngineGuard.Check(this, capability) is { } blocked)
            return blocked;
        try
        {
            return await game.RunAsync(body).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Penumbra IPC call for {Capability} failed.", capability);
            return EngineResult.Fail(EngineStatus.Failed, ex.Message);
        }
    }

    public void Dispose()
    {
        events.Dispose();
        UpdateMetaWatcher(null);
    }
}

internal static class BuilderExtensions
{
    public static EngineCapabilitySetBuilder Apply(this EngineCapabilitySetBuilder b, Func<EngineCapabilitySetBuilder, EngineCapabilitySetBuilder> f) => f(b);
}
