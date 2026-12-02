using Dalamud.Plugin.Services;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Profiles;

namespace Wardrobe.Plugin;

/// <summary>The logged-in character from Dalamud's <see cref="IPlayerState"/>, read on the framework thread.</summary>
internal sealed class DalamudCurrentCharacter(IPlayerState player, IGameThreadDispatcher game) : ICurrentCharacterSource
{
    public Task<CurrentCharacter?> GetAsync(CancellationToken ct = default)
        => game.RunAsync(() =>
        {
            if (!player.IsLoaded || player.ContentId == 0)
                return null;
            var world = player.HomeWorld.ValueNullable?.Name.ToString();
            return new CurrentCharacter(player.ContentId, player.CharacterName, string.IsNullOrEmpty(world) ? null : world);
        });
}
