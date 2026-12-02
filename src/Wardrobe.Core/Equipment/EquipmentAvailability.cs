using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Equipment;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Library;
using Wardrobe.Contracts.Profiles;
using Wardrobe.Core.GameData;
using Wardrobe.Core.Library;
using Wardrobe.Core.Profiles;

namespace Wardrobe.Core.Equipment;

public enum Availability
{
    /// <summary>No installed mod changes this item's model.</summary>
    Available,
    /// <summary>Installed mods change it, none of them is on.</summary>
    Associated,
    /// <summary>One enabled mod changes it.</summary>
    InUse,
    /// <summary>Two or more enabled mods change the same model: priority decides.</summary>
    Conflict,
    /// <summary>A reservation in effect covers its model.</summary>
    Reserved,
}

public sealed record ModOnModel(ModId Mod, string Name, bool Enabled, int Priority);

/// <summary>One gear item: its models (an item can occupy two slots), the mods that change those models and its status.</summary>
public sealed record EquipmentEntry(
    uint ItemId,
    string Name,
    IReadOnlyList<ModelKey> Models,
    int Variant,
    IReadOnlyList<ModOnModel> Mods,
    // Other items using the same model(s): a mod for this model shows on all of them.
    int SharedWith,
    IReadOnlyList<EquipmentReservation> Reservations,
    Availability Status)
{
    public int EnabledMods => Mods.Count(m => m.Enabled);
}

/// <summary>
/// Equipment availability: every gear item from game data, which mods change its model, whether other items share the model,
/// reservations, and a status. Model = set + slot; variant-specific texture/material changes are counted per model too
/// (a mod changing only one variant's textures is listed for every item of that model; the detail view says so).
/// </summary>
public sealed class EquipmentAvailability
{
    private readonly Dictionary<ModelKey, List<EquipmentModel>> itemsByModel;
    private readonly Dictionary<ModelKey, List<ModOnModel>> modsByModel;

    public IReadOnlyList<EquipmentEntry> Entries { get; }

    private EquipmentAvailability(IReadOnlyList<EquipmentEntry> entries, Dictionary<ModelKey, List<EquipmentModel>> items, Dictionary<ModelKey, List<ModOnModel>> mods)
    {
        Entries = entries;
        itemsByModel = items;
        modsByModel = mods;
    }

    public IReadOnlyList<EquipmentModel> ItemsOn(ModelKey model) => itemsByModel.TryGetValue(model, out var l) ? l : [];
    public IReadOnlyList<ModOnModel> ModsOn(ModelKey model) => modsByModel.TryGetValue(model, out var l) ? l : [];

    /// <param name="inEffect">Reservations that apply now (see <see cref="Applies"/>); all others are ignored for the status.</param>
    public static EquipmentAvailability Build(
        IReadOnlyList<EquipmentModel> equipment,
        IReadOnlyDictionary<ModId, IReadOnlyList<AffectedItem>> affected,
        IReadOnlyDictionary<ModId, ModOnModel> mods,
        IReadOnlyList<EquipmentReservation> inEffect)
    {
        var itemsByModel = new Dictionary<ModelKey, List<EquipmentModel>>();
        foreach (var e in equipment)
        {
            var key = new ModelKey(ModelKey.KindForSlot(e.SlotCode), e.SetId, e.SlotCode);
            if (!itemsByModel.TryGetValue(key, out var list))
                itemsByModel[key] = list = [];
            list.Add(e);
        }

        var modsByModel = new Dictionary<ModelKey, List<ModOnModel>>();
        foreach (var (mod, items) in affected)
        {
            if (!mods.TryGetValue(mod, out var info))
                continue;
            foreach (var key in items.Where(i => i.Kind == GameEntityKind.Item).Select(i => ModelKey.Parse(i.Via)).OfType<ModelKey>().Distinct())
            {
                if (!modsByModel.TryGetValue(key, out var list))
                    modsByModel[key] = list = [];
                list.Add(info);
            }
        }

        foreach (var list in modsByModel.Values)
            list.Sort((a, b) => a.Enabled != b.Enabled ? b.Enabled.CompareTo(a.Enabled) : b.Priority != a.Priority ? b.Priority.CompareTo(a.Priority)
                : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        var reservedBy = inEffect.GroupBy(r => r.Model).ToDictionary(g => g.Key, g => g.ToList());

        var entries = equipment.Where(e => e.Name.Length > 0).GroupBy(e => e.ItemId).Select(g =>
            {
                var models = g.Select(e => new ModelKey(ModelKey.KindForSlot(e.SlotCode), e.SetId, e.SlotCode)).Distinct().ToList();
                var onModels = models.SelectMany(m => modsByModel.TryGetValue(m, out var l) ? l : []).DistinctBy(m => m.Mod).ToList();
                var shared = models.SelectMany(m => itemsByModel[m]).Select(i => i.ItemId).Where(id => id != g.Key).Distinct().Count();
                var reservations = models.SelectMany(m => reservedBy.TryGetValue(m, out var r) ? r : []).ToList();
                var enabled = onModels.Count(m => m.Enabled);
                var status = reservations.Count > 0 ? Availability.Reserved
                    : enabled >= 2 ? Availability.Conflict
                    : enabled == 1 ? Availability.InUse
                    : onModels.Count > 0 ? Availability.Associated
                    : Availability.Available;
                return new EquipmentEntry(g.Key, g.First().Name, models, g.First().Variant, onModels, shared, reservations, status);
            })
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new EquipmentAvailability(entries, itemsByModel, modsByModel);
    }

    /// <summary>Whether a reservation is in effect for this character/collection (outfit reservations always count).</summary>
    public static bool Applies(EquipmentReservation r, CharacterProfile? profile, CollectionId? collection) => r.Scope switch
    {
        ReservationScope.Global or ReservationScope.Outfit => true,
        ReservationScope.Profile => profile is not null && r.ScopeRef == profile.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ReservationScope.Collection => collection is { } c && r.ScopeRef == c.Value.ToString("D"),
        _ => false,
    };

    /// <summary>Items in the same slot with no mods and no reservation, for finding a free item quickly.</summary>
    public IEnumerable<EquipmentEntry> FreeIn(string slot)
        => Entries.Where(e => e.Status == Availability.Available && e.Models.Any(m => m.Slot == slot));
}

/// <summary>Builds <see cref="EquipmentAvailability"/> from game data, the analysed library and reservations; keeps reservations.</summary>
public sealed class EquipmentService(GameDataHolder gameData, CategoryIndex categories, ModLibraryService library, IReservationStore store, ProfileService? profiles = null)
{
    private IReadOnlyList<EquipmentReservation> reservations = [];

    public IReadOnlyList<EquipmentReservation> Reservations => reservations;

    public event Action? Changed;

    public async Task ReloadAsync(CancellationToken ct = default)
    {
        reservations = await store.GetAllAsync(ct).ConfigureAwait(false);
        Changed?.Invoke();
    }

    /// <summary>Null until game data is loaded.</summary>
    public EquipmentAvailability? Build()
    {
        if (gameData.Current is not { } data)
            return null;
        var rows = library.Snapshot.Mods.ToDictionary(r => r.Id, r => new ModOnModel(r.Id, r.Name, r.Enabled, r.Priority));
        var collection = library.Snapshot.Collection?.Id;
        var inEffect = reservations.Where(r => EquipmentAvailability.Applies(r, profiles?.Active, collection)).ToList();
        return EquipmentAvailability.Build(data.EquipmentItems, categories.AllAffected, rows, inEffect);
    }

    public async Task ReserveAsync(EquipmentReservation reservation, CancellationToken ct = default)
    {
        await store.AddAsync(reservation, ct).ConfigureAwait(false);
        await ReloadAsync(ct).ConfigureAwait(false);
    }

    public async Task UnreserveAsync(long id, CancellationToken ct = default)
    {
        await store.DeleteAsync(id, ct).ConfigureAwait(false);
        await ReloadAsync(ct).ConfigureAwait(false);
    }

    /// <summary>A short label for a reservation's scope.</summary>
    public string ScopeLabel(EquipmentReservation r) => r.Scope switch
    {
        ReservationScope.Global => "everyone",
        ReservationScope.Profile => $"profile {profiles?.Profiles.FirstOrDefault(p => p.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) == r.ScopeRef)?.Name ?? r.ScopeRef}",
        ReservationScope.Collection => r.ScopeRef == library.Snapshot.Collection?.Id.Value.ToString("D") ? $"collection {library.Snapshot.Collection!.Name}" : "another collection",
        ReservationScope.Outfit => $"outfit {r.ScopeRef}",
        _ => r.Scope.ToString(),
    };
}
