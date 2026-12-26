using Wardrobe.Contracts.Imports;
using Wardrobe.Core.NativeLook;

namespace Wardrobe.Core.Tests;

public sealed class HideWeaponTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeGame : IWeaponGame
    {
        public bool WeaponShown = true;
        public int WeaponShows;
        public event Action? Tick;
        public void Frame() => Tick?.Invoke();
        public void HideWeapons() => WeaponShown = false;

        public void ShowWeapons()
        {
            WeaponShows++;
            WeaponShown = true;
        }
    }

    private sealed class Settings : ISettingsStore
    {
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Values = [];
        public TaskCompletionSource? Wait;

        public async Task<string?> GetAsync(string key, CancellationToken ct = default)
        {
            var value = Values.GetValueOrDefault(key);
            if (Wait is not null)
                await Wait.Task;
            return value;
        }

        public Task SetAsync(string key, string value, CancellationToken ct = default)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Stays_hidden_until_switched_off()
    {
        var game = new FakeGame();
        var weapon = new HideWeapon(game, new Settings());
        game.Frame();
        Assert.True(game.WeaponShown);

        await weapon.SetAsync(true, Ct);
        game.Frame();
        Assert.False(game.WeaponShown);
        game.WeaponShown = true; // the character was loaded anew
        game.Frame();
        Assert.False(game.WeaponShown);

        await weapon.SetAsync(false, Ct);
        game.Frame();
        game.Frame();
        Assert.True(game.WeaponShown);
        Assert.Equal(1, game.WeaponShows); // afterwards the game decides alone
    }

    [Fact]
    public async Task Is_remembered_and_gives_the_weapon_back_when_Wardrobe_closes()
    {
        var (game, settings) = (new FakeGame(), new Settings());
        await new HideWeapon(new FakeGame(), settings).SetAsync(true, Ct);

        var weapon = new HideWeapon(game, settings);
        await weapon.LoadAsync(Ct);
        Assert.True(weapon.On);
        game.Frame();
        Assert.False(game.WeaponShown);
        weapon.Dispose();
        Assert.True(game.WeaponShown);
        game.Frame();
        Assert.True(game.WeaponShown);
    }

    [Fact]
    public async Task A_click_counts_before_it_is_saved()
    {
        var settings = new Settings();
        var weapon = new HideWeapon(new FakeGame(), settings);
        var first = weapon.SetAsync(true, Ct);
        Assert.True(weapon.On);
        var second = weapon.SetAsync(false, Ct);
        Assert.False(weapon.On);
        await Task.WhenAll(first, second);
        Assert.Equal("false", settings.Values[HideWeapon.SettingsKey]);
    }

    [Fact]
    public async Task A_slow_start_does_not_undo_a_click()
    {
        var settings = new Settings { Wait = new TaskCompletionSource() };
        var weapon = new HideWeapon(new FakeGame(), settings);
        var load = weapon.LoadAsync(Ct);
        await weapon.SetAsync(true, Ct);
        settings.Wait.SetResult();
        await load;
        Assert.True(weapon.On);
    }
}
