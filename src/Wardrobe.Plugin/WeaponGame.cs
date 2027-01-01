using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Wardrobe.Core.NativeLook;

namespace Wardrobe.Plugin;

/// <summary>
/// Hides the local player's weapons the way the game does for "hide weapons when sheathed", but only with the mark on each weapon
/// (docs/API_COMPATIBILITY.md). The character's own setting (<c>IsWeaponHidden</c>) stays untouched: portraits compare it, and Glamourer saves it.
/// The game ignores the mark by itself while a weapon or tool is in hand. No hooks, nothing is sent to the server.
/// </summary>
internal sealed class WeaponGame : IWeaponGame, IDisposable
{
    private const int GPosePlayer = 201; // group pose shows a copy of the player here

    private readonly IObjectTable objects;
    private readonly IClientState client;
    private readonly IFramework framework;

    public WeaponGame(IObjectTable objects, IClientState client, IFramework framework)
    {
        this.objects = objects;
        this.client = client;
        this.framework = framework;
        framework.Update += OnUpdate;
    }

    public event System.Action? Tick;

    private void OnUpdate(IFramework _) => Tick?.Invoke();

    public void HideWeapons() => ForMe(true);

    public void ShowWeapons() => ForMe(false);

    private unsafe void ForMe(bool hide)
    {
        // Off the main thread the game's memory must not be touched.
        if (!framework.IsInFrameworkUpdateThread || objects.LocalPlayer is not { } player)
            return;
        Mark((Character*)player.Address, hide);
        if (client.IsGPosing && objects[GPosePlayer] is { ObjectKind: Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Pc } copy)
            Mark((Character*)copy.Address, hide);
    }

    private static unsafe void Mark(Character* who, bool hide)
    {
        // Here the game hides a marked weapon for certain. Otherwise (drawn, a tool at work, transformed) it is left to the game's next change.
        var plain = !who->IsWeaponDrawn && who->TransformationId == 0
                    && who->Mode is not (CharacterModes.Crafting or CharacterModes.Gathering or CharacterModes.MateriaAttach);
        // The player's own setting hides them anyway: then there is nothing to give back.
        if (!hide && who->DrawData.IsWeaponHidden)
            return;
        foreach (ref var weapon in who->DrawData.WeaponData)
            Mark(ref weapon, hide, plain);
        foreach (ref var weapon in who->DrawData.UnkWeaponData)
            Mark(ref weapon, hide, plain);
    }

    private static unsafe void Mark(ref DrawObjectData weapon, bool hide, bool plain)
    {
        if (weapon.IsHidden == hide)
            return; // the usual case: nothing is written
        weapon.IsHidden = hide;
        if (weapon.Weapon == null)
            return;
        if (hide && plain)
            weapon.Weapon->IsVisible = false;
        else if (!hide && System.Runtime.CompilerServices.Unsafe.As<byte, ushort>(ref weapon.State) == 0) // no other reason to hide it
            weapon.Weapon->IsVisible = true;
    }

    public void Dispose() => framework.Update -= OnUpdate;
}
