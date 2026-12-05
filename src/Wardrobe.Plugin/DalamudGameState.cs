using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Wardrobe.Contracts.Automation;
using Wardrobe.Core.Automation;

namespace Wardrobe.Plugin;

/// <summary>
/// The local player's job, character and "is it safe to change the look" state for automation, from Dalamud (API 15, checked in
/// Dalamud.xml): <c>IClientState.ClassJobChanged</c>, <c>Login</c>, <c>TerritoryChanged</c>, <c>IsLoggedIn</c>, <c>IsGPosing</c>;
/// <c>ICondition</c> flags InCombat, BetweenAreas(51), OccupiedInCutSceneEvent, WatchingCutscene(78), LoggingOut;
/// <c>IPlayerState.IsLoaded/ClassJob/CharacterName/HomeWorld</c>; <c>IObjectTable.LocalPlayer</c>. Values are read on the framework
/// thread each frame (a few field reads) and cached; <see cref="BlocksChanged"/> fires only when they change.
/// </summary>
internal sealed class DalamudGameState : IGameStateSource, IDisposable
{
    private readonly IClientState client;
    private readonly ICondition condition;
    private readonly IPlayerState player;
    private readonly IObjectTable objects;
    private readonly IFramework framework;
    private volatile GameBlock blocks = GameBlock.NotLoggedIn;
    private volatile uint job;
    private (string Name, uint WorldId)? character;

    public DalamudGameState(IClientState client, ICondition condition, IPlayerState player, IObjectTable objects, IFramework framework)
    {
        this.client = client;
        this.condition = condition;
        this.player = player;
        this.objects = objects;
        this.framework = framework;
        client.ClassJobChanged += OnClassJobChanged;
        client.Login += OnLogin;
        client.TerritoryChanged += OnTerritoryChanged;
        framework.Update += OnUpdate;
    }

    public uint CurrentJob => job;
    public (string Name, uint WorldId)? Character => character;
    public GameBlock Blocks => blocks;

    public event Action<uint>? JobChanged;
    public event Action? LoggedIn;
    public event Action? TerritoryChanged;
    public event Action? BlocksChanged;

    private void OnClassJobChanged(uint classJobId)
    {
        job = classJobId;
        JobChanged?.Invoke(classJobId);
    }

    private void OnLogin()
    {
        Refresh();
        LoggedIn?.Invoke();
    }

    private void OnTerritoryChanged(uint territory) => TerritoryChanged?.Invoke();

    private void OnUpdate(IFramework _) => Refresh();

    private void Refresh()
    {
        var loaded = client.IsLoggedIn && player.IsLoaded && objects.LocalPlayer is not null;
        var b = GameBlock.None;
        if (!loaded || condition[ConditionFlag.LoggingOut])
            b |= GameBlock.NotLoggedIn;
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51])
            b |= GameBlock.BetweenAreas;
        if (condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78]
            || client.IsGPosing)
            b |= GameBlock.Cutscene;
        if (condition[ConditionFlag.InCombat])
            b |= GameBlock.Combat;

        job = loaded ? player.ClassJob.RowId : 0;
        character = loaded ? (player.CharacterName, player.HomeWorld.RowId) : null;
        if (b != blocks)
        {
            blocks = b;
            BlocksChanged?.Invoke();
        }
    }

    public void Dispose()
    {
        client.ClassJobChanged -= OnClassJobChanged;
        client.Login -= OnLogin;
        client.TerritoryChanged -= OnTerritoryChanged;
        framework.Update -= OnUpdate;
    }
}

/// <summary>While automation has a request waiting (combat, loading, Glamourer starting…), asks it to try again about once a second.</summary>
internal sealed class AutomationPump : IDisposable
{
    private readonly IFramework framework;
    private readonly AutomationService automation;
    private DateTime next;

    public AutomationPump(IFramework framework, AutomationService automation)
    {
        this.framework = framework;
        this.automation = automation;
        framework.Update += OnUpdate;
    }

    private void OnUpdate(IFramework _)
    {
        if (!automation.HasPending || DateTime.UtcNow < next)
            return;
        next = DateTime.UtcNow.AddSeconds(1);
        automation.Poll();
    }

    public void Dispose() => framework.Update -= OnUpdate;
}
