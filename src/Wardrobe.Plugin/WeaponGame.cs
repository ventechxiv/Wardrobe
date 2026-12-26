using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Wardrobe.Core.NativeLook;

namespace Wardrobe.Plugin;

/// <summary>
/// The game's own "hide weapons when sheathed", on the local player's character only (FFXIVClientStructs, docs/API_COMPATIBILITY.md): the
/// player's setting stays as it is, and the game itself shows the weapon while it is drawn. No hooks, nothing is sent to the server.
/// </summary>
internal sealed class WeaponGame : IWeaponGame, IDisposable
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(0.5);

    private readonly IObjectTable objects;
    private readonly IFramework framework;
    private DateTime nextSheathe;
    private bool sheathed; // Wardrobe switched it on for this character

    public WeaponGame(IObjectTable objects, IFramework framework)
    {
        this.objects = objects;
        this.framework = framework;
        framework.Update += OnUpdate;
    }

    public event System.Action? Tick;

    private void OnUpdate(IFramework _) => Tick?.Invoke();

    public unsafe void HideWeapons()
    {
        var me = Me();
        // Not every frame: Glamourer can answer this one with "keep showing it".
        if (me == null || me->GameObject.DrawObject == null || me->DrawData.IsWeaponHidden || DateTime.UtcNow < nextSheathe)
            return;
        nextSheathe = DateTime.UtcNow + CheckEvery;
        sheathed = true;
        me->DrawData.HideWeapons(true);
    }

    public unsafe void ShowWeapons()
    {
        var me = Me();
        if (sheathed && me != null && me->GameObject.DrawObject != null)
            me->DrawData.HideWeapons(false);
        sheathed = false;
        nextSheathe = default;
    }

    /// <summary>The local player, or null off the main thread, where the game's memory must not be touched.</summary>
    private unsafe Character* Me()
        => framework.IsInFrameworkUpdateThread && objects.LocalPlayer is { } player ? (Character*)player.Address : null;

    public void Dispose() => framework.Update -= OnUpdate;
}
