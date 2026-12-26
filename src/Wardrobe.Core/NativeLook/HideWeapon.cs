using Wardrobe.Contracts.Imports;

namespace Wardrobe.Core.NativeLook;

/// <summary>
/// "Hide my weapon when it's put away": the local player's weapon shows only while it is drawn, whichever job, outfit or Glamourer design
/// is on. Only this PC's picture changes. The choice is remembered.
/// </summary>
public sealed class HideWeapon : IDisposable
{
    public const string SettingsKey = "appearance.hideWeapon";

    private readonly IWeaponGame game;
    private readonly ISettingsStore settings;
    private volatile bool on;
    private volatile bool chosen; // changed by hand: a slow first read must not put the old value back
    private bool hiding; // game thread

    public HideWeapon(IWeaponGame game, ISettingsStore settings)
    {
        this.game = game;
        this.settings = settings;
        game.Tick += OnTick;
    }

    public bool On => on;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        var saved = await settings.GetAsync(SettingsKey, ct).ConfigureAwait(false) == "true";
        if (!chosen)
            on = saved;
    }

    /// <summary>Counts at once; only the saving happens in the background, so a busy moment can't make the tick box lag.</summary>
    public Task SetAsync(bool hide, CancellationToken ct = default)
    {
        chosen = true;
        on = hide;
        return Task.Run(() => settings.SetAsync(SettingsKey, on ? "true" : "false", ct), ct);
    }

    /// <summary>Every frame, because the game goes back to its own setting when it loads the character anew.</summary>
    private void OnTick()
    {
        if (on)
        {
            game.HideWeapons();
            hiding = true;
        }
        else if (hiding)
        {
            hiding = false;
            game.ShowWeapons();
        }
    }

    /// <summary>Call on the game thread, so the weapon is back at once. Otherwise the game does it when it loads the character next.</summary>
    public void Dispose()
    {
        game.Tick -= OnTick;
        if (hiding)
            game.ShowWeapons();
        hiding = false;
    }
}
