using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.GameData;

namespace Wardrobe.Contracts.Reassignment;

/// <summary>
/// A mod shown on another item, as the user applied it (schema v12). Re-applied as a temporary mod whenever the engine connects,
/// as long as the mod's definition still has <see cref="Fingerprint"/>; never silently dropped when it changed.
/// </summary>
public sealed record SavedReassignment(
    long Id,
    ModId Mod,
    string ModName,
    string Fingerprint,
    EquipmentModel Source,
    EquipmentModel Target,
    IReadOnlyList<string> OptionKeys,
    CollectionId Collection,
    DateTimeOffset CreatedAt);

/// <summary>User-owned reassignments. Only explicit user actions write here.</summary>
public interface IReassignmentStore
{
    Task<IReadOnlyList<SavedReassignment>> GetAllAsync(CancellationToken ct = default);
    Task<long> AddAsync(SavedReassignment reassignment, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}
