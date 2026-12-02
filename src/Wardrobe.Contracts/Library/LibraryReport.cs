using Wardrobe.Contracts.Engine;

namespace Wardrobe.Contracts.Library;

/// <summary>
/// Two mods that can replace the same game files. <see cref="FilesA"/>/<see cref="FilesB"/> are each mod's total
/// distinct game paths (all options), so Shared == FilesA == FilesB means identical file sets.
/// </summary>
public sealed record FileOverlap(ModId A, ModId B, int Shared, int FilesA, int FilesB, string Example)
{
    public bool Identical => Shared == FilesA && Shared == FilesB;
}

/// <summary>Read-only queries for the library report. Never changes anything.</summary>
public interface ILibraryReportStore
{
    /// <summary>
    /// Pairs of active mods sharing at least one real game path (mod-invented custom paths excluded), most shared first.
    /// Counts every option, so mods may not actually collide with the options the user has selected.
    /// </summary>
    Task<IReadOnlyList<FileOverlap>> GetFileOverlapsAsync(CancellationToken ct = default);
}
