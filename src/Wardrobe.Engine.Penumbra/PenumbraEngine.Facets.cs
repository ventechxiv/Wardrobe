using System.Text.Json;
using Penumbra.Api.Enums;
using Wardrobe.Contracts.Engine;
using Wardrobe.Core.Engine;
using Wardrobe.Core.Formats.Penumbra;

namespace Wardrobe.Engine.Penumbra;

public sealed partial class PenumbraEngine
{
    // ───────────── IModCatalog ─────────────

    public Task<EngineResult<IReadOnlyList<ModSummary>>> GetModsAsync(CancellationToken ct = default)
        => Call<IReadOnlyList<ModSummary>>(EngineCapability.EnumerateMods, () =>
        {
            var list = getModList.Invoke()
                .Select(kv => new ModSummary(new ModId(kv.Key), kv.Value))
                .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return EngineResult<IReadOnlyList<ModSummary>>.Ok(list);
        });

    public Task<EngineResult<IReadOnlyDictionary<ModId, string>>> GetOrganizationPathsAsync(CancellationToken ct = default)
        => Call<IReadOnlyDictionary<ModId, string>>(EngineCapability.ReadModOrganization, () =>
        {
            // One cheap lookup per mod; all on the framework thread in a single dispatch.
            var paths = new Dictionary<ModId, string>();
            foreach (var dir in getModList.Invoke().Keys)
            {
                var (ec, fullPath, _, _) = getModPath.Invoke(dir);
                if (ec == PenumbraApiEc.Success && !string.IsNullOrEmpty(fullPath))
                    paths[new ModId(dir)] = fullPath;
            }

            return EngineResult<IReadOnlyDictionary<ModId, string>>.Ok(paths);
        });

    public async Task<EngineResult<IReadOnlyList<ModLocalData>>> GetLocalDataAsync(CancellationToken ct = default)
    {
        if (EngineGuard.Check<IReadOnlyList<ModLocalData>>(this, EngineCapability.ReadModLocalData) is { } blocked)
            return blocked;

        var source = PenumbraModDataPath;
        var temp = Path.Combine(Path.GetTempPath(), "Wardrobe");
        return await Task.Run(() =>
        {
            try
            {
                return EngineResult<IReadOnlyList<ModLocalData>>.Ok(PenumbraLocalDataReader.ReadCopy(source, temp));
            }
            catch (Exception ex)
            {
                log.Warning(ex, "Could not read a copy of Penumbra's mod_data.db.");
                return EngineResult<IReadOnlyList<ModLocalData>>.Fail(EngineStatus.Failed, $"Could not read Penumbra's mod_data.db: {ex.Message}");
            }
        }, ct).ConfigureAwait(false);
    }

    public async Task<EngineResult<IReadOnlyList<string>>> GetImagesAsync(ModId mod, CancellationToken ct = default)
    {
        if (EngineGuard.Check<IReadOnlyList<string>>(this, EngineCapability.ReadModMetadata) is { } blocked)
            return blocked;
        if (TryGetModPath(mod) is not { } path)
            return EngineResult<IReadOnlyList<string>>.Fail(EngineStatus.InvalidArgument, $"'{mod}' is not a valid mod folder name.");
        return await Task.Run(() => EngineResult<IReadOnlyList<string>>.Ok(PenumbraModImages.Find(path)), ct).ConfigureAwait(false);
    }

    public Task<EngineResult<string>> GetFolderAsync(ModId mod, CancellationToken ct = default)
    {
        if (EngineGuard.Check<string>(this, EngineCapability.ReadModContents) is { } blocked)
            return Task.FromResult(blocked);
        return Task.FromResult(TryGetModPath(mod) is { } path && Directory.Exists(path)
            ? EngineResult<string>.Ok(path)
            : EngineResult<string>.Fail(EngineStatus.NotFound, $"No folder for '{mod}'."));
    }

    public async Task<EngineResult<ModMetadata>> GetMetadataAsync(ModId mod, CancellationToken ct = default)
    {
        if (EngineGuard.Check<ModMetadata>(this, EngineCapability.ReadModMetadata) is { } blocked)
            return blocked;
        if (TryGetModPath(mod) is not { } path)
            return EngineResult<ModMetadata>.Fail(EngineStatus.InvalidArgument, $"'{mod}' is not a valid mod folder name.");

        // File IO stays off the framework thread.
        return await Task.Run(() =>
        {
            try
            {
                var meta = PenumbraModMetaReader.TryReadFromDirectory(path);
                return meta is null
                    ? EngineResult<ModMetadata>.Fail(EngineStatus.NotFound, $"No meta.json for '{mod}'.")
                    : EngineResult<ModMetadata>.Ok(meta.ToMetadata(mod));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return EngineResult<ModMetadata>.Fail(EngineStatus.Failed, $"Could not read meta.json for '{mod}': {ex.Message}");
            }
        }, ct).ConfigureAwait(false);
    }

    public async Task<EngineResult<ModContents>> GetContentsAsync(ModId mod, CancellationToken ct = default)
    {
        if (EngineGuard.Check<ModContents>(this, EngineCapability.ReadModContents) is { } blocked)
            return blocked;
        if (TryGetModPath(mod) is not { } path)
            return EngineResult<ModContents>.Fail(EngineStatus.InvalidArgument, $"'{mod}' is not a valid mod folder name.");

        return await Task.Run(() =>
        {
            try
            {
                return PenumbraContentsReader.TryReadFromDirectory(path, mod) is { } contents
                    ? EngineResult<ModContents>.Ok(contents)
                    : EngineResult<ModContents>.Fail(EngineStatus.NotFound, $"No meta.json for '{mod}'.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return EngineResult<ModContents>.Fail(EngineStatus.Failed, $"Could not read contents of '{mod}': {ex.Message}");
            }
        }, ct).ConfigureAwait(false);
    }

    public Task<EngineResult<IReadOnlyList<ModOptionGroup>>> GetOptionGroupsAsync(ModId mod, CancellationToken ct = default)
        => Call<IReadOnlyList<ModOptionGroup>>(EngineCapability.ReadModOptions, () =>
        {
            var available = getAvailableModSettings.Invoke(mod.Directory);
            if (available is null)
                return EngineResult<IReadOnlyList<ModOptionGroup>>.Fail(EngineStatus.NotFound, $"Mod '{mod}' not found in Penumbra.");

            var groups = available
                .Select(kv => new ModOptionGroup(kv.Key, PenumbraModMetaReader.ParseGroupType(kv.Value.Item2.ToString()), kv.Value.Item1))
                .ToList();
            return EngineResult<IReadOnlyList<ModOptionGroup>>.Ok(groups);
        });

    public Task<EngineResult> ImportPackageAsync(string packagePath, CancellationToken ct = default)
    {
        if (!File.Exists(packagePath))
            return Task.FromResult(EngineResult.Fail(EngineStatus.InvalidArgument, $"File not found: {packagePath}"));
        return Call(EngineCapability.ImportPackage, () => Map(installMod.Invoke(packagePath), "Import"));
    }

    public Task<EngineResult> DeleteAsync(ModId mod, CancellationToken ct = default)
        => Call(EngineCapability.DeleteMod, () => Map(deleteMod.Invoke(mod.Directory), "Delete"));

    public Task<EngineResult> ReloadAsync(ModId mod, CancellationToken ct = default)
        => Call(EngineCapability.ReloadMod, () => Map(reloadMod.Invoke(mod.Directory), "Reload"));

    /// <summary>Full path of a mod folder, refusing anything that would escape the mod root.</summary>
    private string? TryGetModPath(ModId mod)
    {
        if (modRoot is null || string.IsNullOrWhiteSpace(mod.Directory))
            return null;
        var root = Path.GetFullPath(modRoot);
        var full = Path.GetFullPath(Path.Combine(root, mod.Directory));
        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    // ───────────── IModSettingsService ─────────────

    public Task<EngineResult<ModSettings?>> GetAsync(CollectionId collection, ModId mod, bool ignoreInheritance = false, CancellationToken ct = default)
        => Call<ModSettings?>(EngineCapability.ReadModSettings, () =>
        {
            var (ec, s) = getCurrentModSettings.Invoke(collection.Value, mod.Directory, string.Empty, ignoreInheritance);
            if (ec != PenumbraApiEc.Success)
                return new EngineResult<ModSettings?>(Map(ec, "Read settings").Status, null, Map(ec, "Read settings").Message);
            // Success with no value = the mod has no settings in this collection (i.e. disabled, never configured).
            return EngineResult<ModSettings?>.Ok(s is { } v ? ToSettings(v.Item1, v.Item2, v.Item3, v.Item4, false) : null);
        });

    public Task<EngineResult<IReadOnlyDictionary<ModId, ModSettings>>> GetAllAsync(CollectionId collection, bool ignoreInheritance = false, CancellationToken ct = default)
        => Call<IReadOnlyDictionary<ModId, ModSettings>>(EngineCapability.ReadModSettings, () =>
        {
            var (ec, all) = getAllModSettings.Invoke(collection.Value, ignoreInheritance, ignoreTemporary: false, key: 0);
            if (ec != PenumbraApiEc.Success || all is null)
            {
                var r = Map(ec, "Read collection settings");
                return new EngineResult<IReadOnlyDictionary<ModId, ModSettings>>(r.IsSuccess ? EngineStatus.Failed : r.Status, null, r.Message ?? "No data.");
            }

            var map = all.ToDictionary(
                kv => new ModId(kv.Key),
                kv => ToSettings(kv.Value.Item1, kv.Value.Item2, kv.Value.Item3, kv.Value.Item4, kv.Value.Item5));
            return EngineResult<IReadOnlyDictionary<ModId, ModSettings>>.Ok(map);
        });

    public Task<EngineResult> SetEnabledAsync(CollectionId collection, ModId mod, bool enabled, CancellationToken ct = default)
        => Call(EngineCapability.SetModEnabled, () => Map(trySetMod.Invoke(collection.Value, mod.Directory, enabled), enabled ? "Enable" : "Disable"));

    public Task<EngineResult> SetPriorityAsync(CollectionId collection, ModId mod, int priority, CancellationToken ct = default)
        => Call(EngineCapability.SetModPriority, () => Map(trySetModPriority.Invoke(collection.Value, mod.Directory, priority), "Set priority"));

    public Task<EngineResult> SetOptionsAsync(CollectionId collection, ModId mod, string group, IReadOnlyList<string> options, CancellationToken ct = default)
        => Call(EngineCapability.SetModOptions, () => Map(trySetModSettings.Invoke(collection.Value, mod.Directory, group, options), "Set options"));

    public Task<EngineResult> SetInheritAsync(CollectionId collection, ModId mod, bool inherit, CancellationToken ct = default)
        => Call(EngineCapability.SetModInheritance, () => Map(tryInheritMod.Invoke(collection.Value, mod.Directory, inherit), "Set inheritance"));

    private static ModSettings ToSettings(bool enabled, int priority, Dictionary<string, List<string>> options, bool inherited, bool temporary)
        => new(enabled, priority,
            options.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value),
            inherited, temporary);

    // ───────────── ICollectionService ─────────────

    public Task<EngineResult<IReadOnlyList<CollectionInfo>>> GetCollectionsAsync(CancellationToken ct = default)
        => Call<IReadOnlyList<CollectionInfo>>(EngineCapability.ListCollections, () =>
            EngineResult<IReadOnlyList<CollectionInfo>>.Ok(getCollections.Invoke()
                .Select(kv => new CollectionInfo(new CollectionId(kv.Key), kv.Value))
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList()));

    public Task<EngineResult<IReadOnlyList<CollectionAssignment>>> GetAssignmentsAsync(CancellationToken ct = default)
        => Call<IReadOnlyList<CollectionAssignment>>(EngineCapability.ReadCollectionAssignments, () =>
        {
            var list = new List<CollectionAssignment>();
            void Add(ApiCollectionType type, CollectionRole role)
            {
                if (getCollection.Invoke(type) is { } c)
                    list.Add(new CollectionAssignment(role, new CollectionId(c.Id), c.Name));
            }

            Add(ApiCollectionType.Default, CollectionRole.Base);
            Add(ApiCollectionType.Interface, CollectionRole.Interface);
            Add(ApiCollectionType.Current, CollectionRole.Current);
            Add(ApiCollectionType.Yourself, CollectionRole.Yourself);
            return EngineResult<IReadOnlyList<CollectionAssignment>>.Ok(list);
        });

    public async Task<EngineResult<CollectionInheritance>> GetInheritanceAsync(CollectionId collection, CancellationToken ct = default)
    {
        if (EngineGuard.Check<CollectionInheritance>(this, EngineCapability.ReadCollectionInheritance) is { } blocked)
            return blocked;

        var dir = PenumbraCollectionsDirectory;
        return await Task.Run(() =>
        {
            try
            {
                return PenumbraCollectionFile.TryReadInheritance(dir, collection) is { } inh
                    ? EngineResult<CollectionInheritance>.Ok(inh)
                    : EngineResult<CollectionInheritance>.Fail(EngineStatus.NotFound, "Collection file not found.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return EngineResult<CollectionInheritance>.Fail(EngineStatus.Failed, ex.Message);
            }
        }, ct).ConfigureAwait(false);
    }

    public Task<EngineResult<CollectionInfo>> GetLocalPlayerCollectionAsync(CancellationToken ct = default)
        => Call<CollectionInfo>(EngineCapability.ReadCollectionAssignments, () =>
        {
            // Object table index 0 is the local player.
            var (valid, _, effective) = getCollectionForObject.Invoke(0);
            return valid
                ? EngineResult<CollectionInfo>.Ok(new CollectionInfo(new CollectionId(effective.Id), effective.Name))
                : EngineResult<CollectionInfo>.Fail(EngineStatus.NotFound, "No local player (not logged in?).");
        });

    // ───────────── IResourceResolver ─────────────

    public Task<EngineResult<string>> ResolveAsync(CollectionId collection, string gamePath, CancellationToken ct = default)
        => Call<string>(EngineCapability.ResolvePath, () =>
        {
            var ec = resolvePath.Invoke(collection.Value, gamePath, out var resolved);
            var r = Map(ec, "Resolve");
            return r.IsSuccess
                ? EngineResult<string>.Ok(resolved ?? gamePath)
                : new EngineResult<string>(r.Status, null, r.Message);
        });

    public Task<EngineResult<IReadOnlyDictionary<string, object?>>> GetChangedItemsAsync(ModId mod, CancellationToken ct = default)
        => Call<IReadOnlyDictionary<string, object?>>(EngineCapability.ReadChangedItems, () =>
            EngineResult<IReadOnlyDictionary<string, object?>>.Ok(getChangedItems.Invoke(mod.Directory, string.Empty)));

    // ───────────── ITemporaryModService ─────────────
    // AddTemporaryMod(tag, collectionId, paths, manipString, priority) / RemoveTemporaryMod(tag, collectionId, priority),
    // Penumbra.Api 5.19.2 (IPenumbraApiTemporary XML docs).

    public Task<EngineResult> AddAsync(string tag, CollectionId collection, IReadOnlyDictionary<string, string> paths, string manipulations, int priority, CancellationToken ct = default)
        => Call(EngineCapability.TemporaryMods, () =>
            Map(addTemporaryMod.Invoke(tag, collection.Value, new Dictionary<string, string>(paths), manipulations, priority), "Add temporary mod"));

    public Task<EngineResult> RemoveAsync(string tag, CollectionId collection, int priority, CancellationToken ct = default)
        => Call(EngineCapability.TemporaryMods, () => Map(removeTemporaryMod.Invoke(tag, collection.Value, priority), "Remove temporary mod"));

    public EngineResult RemoveNow(string tag, CollectionId collection, int priority)
    {
        if (EngineGuard.Check(this, EngineCapability.TemporaryMods) is { } blocked)
            return blocked;
        try { return Map(removeTemporaryMod.Invoke(tag, collection.Value, priority), "Remove temporary mod"); }
        catch (Exception ex)
        {
            log.Warning(ex, "Could not remove temporary mod {Tag}.", tag);
            return EngineResult.Fail(EngineStatus.Failed, ex.Message);
        }
    }

    // ───────────── IRedrawService ─────────────

    public Task<EngineResult> RedrawAsync(RedrawScope scope, CollectionId? collection = null, CancellationToken ct = default)
        => Call(EngineCapability.Redraw, () =>
        {
            switch (scope)
            {
                case RedrawScope.LocalPlayer:
                    redrawObject.Invoke(0);
                    return EngineResult.Ok();
                case RedrawScope.All:
                    redrawAll.Invoke();
                    return EngineResult.Ok();
                case RedrawScope.CollectionMembers when collection is { IsNone: false } c:
                    redrawCollectionMembers.Invoke(c.Value);
                    return EngineResult.Ok();
                default:
                    return EngineResult.Fail(EngineStatus.InvalidArgument, "A collection is required for this redraw scope.");
            }
        });
}
