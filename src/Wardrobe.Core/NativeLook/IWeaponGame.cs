namespace Wardrobe.Core.NativeLook;

/// <summary>The part of the game "Hide my weapon when it's put away" needs. Everything here runs on the game thread.</summary>
public interface IWeaponGame
{
    /// <summary>Once per frame.</summary>
    event Action? Tick;

    /// <summary>Keeps the weapon out of sight while it is sheathed. Made to be called every frame; does nothing while there is no character.</summary>
    void HideWeapons();

    /// <summary>Ends <see cref="HideWeapons"/>: weapons follow the game's own setting again.</summary>
    void ShowWeapons();
}
