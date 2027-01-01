using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Microsoft.Extensions.DependencyInjection;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Contracts.GameData;
using Wardrobe.Core.Engine;
using Wardrobe.Core.GameData;
using Wardrobe.GameData;
using Wardrobe.Core.Imports;
using Wardrobe.Core.Library;
using Wardrobe.Core.NativeLook;
using Wardrobe.Core.Outfits;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Contracts.Profiles;
using Wardrobe.Contracts.Equipment;
using Wardrobe.Core.Equipment;
using Wardrobe.Core.Profiles;
using Wardrobe.Integrations.Glamourer;
using Wardrobe.Core.Priority;
using Wardrobe.Core.Reassignment;
using Wardrobe.Contracts.Reassignment;
using Wardrobe.Contracts.Priority;
using Wardrobe.Contracts.Imports;
using Wardrobe.Contracts.Automation;
using Wardrobe.Core.Automation;
using Wardrobe.Database;
using Wardrobe.Engine.Penumbra;
using Wardrobe.UI;

namespace Wardrobe.Plugin;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/wardrobe";
    private const string OutfitsCommand = "/outfits";

    private readonly IDalamudPluginInterface pi;
    private readonly ICommandManager commands;
    private readonly ServiceProvider services;
    private readonly WindowSystem windows = new("Wardrobe");
    private readonly MainWindow mainWindow;
    private readonly ScreenshotCapture capture;
    private readonly ScreenshotTaker screenshots;
    private readonly IFramework framework;

    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IFramework framework, IDataManager dataManager, INotificationManager notifications, ITextureProvider textures, IPlayerState playerState, IPluginLog log,
        IClientState clientState, ICondition condition, IObjectTable objectTable, ITextureReadbackProvider textureReadback, IGameGui gameGui, IKeyState keyState)
    {
        this.pi = pi;
        this.commands = commands;

        services = new ServiceCollection()
            .AddWardrobeEngine(pi, framework, log)
            .AddWardrobeLibrary(pi, dataManager)
            .AddWardrobeImports(notifications, log)
            .AddWardrobePriority()
            .AddWardrobeEquipment()
            .AddWardrobeReassignment(pi, dataManager)
            .AddWardrobeOutfits(pi, playerState, objectTable, clientState)
            .AddWardrobeAutomation(pi, framework, dataManager, clientState, condition, playerState, objectTable)
            .AddWardrobeImaging(pi, log, textures, textureReadback, gameGui, keyState, objectTable)
            .AddWardrobeUi(textures, commands)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        mainWindow = services.GetRequiredService<MainWindow>();
        windows.AddWindow(mainWindow);
        windows.AddWindow(services.GetRequiredService<CorrectionWindow>());
        windows.AddWindow(services.GetRequiredService<ReassignmentWindow>());
        windows.AddWindow(services.GetRequiredService<SaveOutfitWindow>());
        windows.AddWindow(services.GetRequiredService<ImportDesignsWindow>());
        windows.AddWindow(services.GetRequiredService<AutomateOutfitWindow>());
        windows.AddWindow(services.GetRequiredService<AutomationWindow>());
        windows.AddWindow(services.GetRequiredService<ScreenshotEditorWindow>());
        windows.AddWindow(services.GetRequiredService<StudioWindow>());
        windows.AddWindow(services.GetRequiredService<ManageVariantsWindow>());
        var whatsNew = services.GetRequiredService<WhatsNewWindow>();
        windows.AddWindow(whatsNew);
        services.GetRequiredService<AutomationPump>();

        commands.AddHandler(Command, new CommandInfo((_, args) =>
        {
            if (args.Trim().Equals("changelog", StringComparison.OrdinalIgnoreCase))
                whatsNew.ShowAll();
            else
                mainWindow.Toggle();
        })
        {
            HelpMessage = "Open the Wardrobe window. /wardrobe changelog shows what changed in each version.",
        });
        commands.AddHandler(OutfitsCommand, new CommandInfo((_, _) => mainWindow.ShowOutfits())
        {
            HelpMessage = "Open Wardrobe on the Outfits tab.",
        });

        capture = services.GetRequiredService<ScreenshotCapture>();
        screenshots = services.GetRequiredService<ScreenshotTaker>();
        this.framework = framework;
        framework.Update += OnFrameworkUpdate;
        // Wardrobe stays usable in GPose, so outfit screenshots can be taken there.
        pi.UiBuilder.DisableGposeUiHide = true;
        pi.UiBuilder.Draw += DrawUi;
        pi.UiBuilder.OpenMainUi += mainWindow.Toggle;

        // Created before the engine starts so it sees the first HealthChanged and runs the initial scan.
        var sync = services.GetRequiredService<LibrarySyncService>();
        // Penumbra has no event for collection assignments: checked every few seconds (one IPC read).
        sync.WatchCollection(TimeSpan.FromSeconds(5));
        var categoryIndex = services.GetRequiredService<CategoryIndex>();
        // Re-applies saved item changes whenever Penumbra connects (temporary mods do not survive a Penumbra restart).
        services.GetRequiredService<ReassignmentService>();

        // Database first, then the engine. Nothing here blocks plugin load or the framework thread.
        var db = services.GetRequiredService<WardrobeDatabase>();
        var engine = services.GetRequiredService<IModEngine>();
        _ = Task.Run(async () =>
        {
            if (db.TryInitialize() is { } d)
                log.Information("Wardrobe database ready: SQLite {Version}, schema v{Schema}, FTS5 {Fts}", d.SqliteVersion, d.SchemaVersion, d.Fts5Available);
            else
                log.Error("Wardrobe database unavailable: {Error}", db.InitializationError ?? "unknown");

            // Download watching is read-only and needs the database (history, settings).
            if (db.Diagnostics is not null)
            {
                // Each step on its own: one that fails is logged and the rest still load (same order as before).
                await StartupSteps.RunAsync(
                [
                    new("Could not start the download watcher.", () => services.GetRequiredService<DownloadWatcher>().StartAsync()),
                    new("Could not start the import queue.", () => services.GetRequiredService<ImportQueue>().StartAsync()),
                    new("Could not load Smart Priority settings.", () => services.GetRequiredService<SmartPriorityService>().LoadSettingsAsync()),
                    new("Could not load character profiles.", () => services.GetRequiredService<ProfileService>().ReloadAsync()),
                    new("Could not load the weapon setting.", () => services.GetRequiredService<HideWeapon>().LoadAsync()),
                    new("Could not load the items you always wear.", () => services.GetRequiredService<AlwaysWorn>().LoadAsync()),
                    // Automation needs the outfits before the Outfits tab is ever opened (logging in wears the job's outfit).
                    new("Could not load outfits.", () => services.GetRequiredService<OutfitService>().ReloadAsync()),
                    new("Could not load outfit automation.", () => services.GetRequiredService<AutomationService>().LoadAsync()),
                ], (ex, message) => log.Warning(ex, message)).ConfigureAwait(false);

                // After an update, shows what changed (once per version; the last version seen is kept in Wardrobe's settings).
                try { await whatsNew.ShowIfUpdatedAsync(typeof(Plugin).Assembly.GetName().Version ?? new Version(0, 0)).ConfigureAwait(false); }
                catch (Exception ex) { log.Warning(ex, "Could not check for release notes."); }
            }

            // Game data loads in parallel (it can take seconds); the mod list does not wait for it.
            var gameData = services.GetRequiredService<GameDataHolder>();
            var gameDataTask = Task.Run(() =>
            {
                if (gameData.Load() is { } gd)
                    log.Information("Wardrobe game data: {Source} {Version} in {Ms} ms", gd.Source, gd.Version, (int)gameData.LoadTime.TotalMilliseconds);
                else
                    log.Warning("Wardrobe game data unavailable: {Error}", gameData.Error ?? "unknown");
            });

            // Show stored categories immediately; the scan below refreshes them.
            if (db.Diagnostics is not null)
            {
                try { await categoryIndex.ReloadAsync().ConfigureAwait(false); }
                catch (Exception ex) { log.Warning(ex, "Could not load stored categories."); }
            }

            try
            {
                var health = await engine.InitializeAsync().ConfigureAwait(false);
                log.Information("Wardrobe engine: {Summary}", health.Summary);
            }
            catch (Exception ex)
            {
                log.Error(ex, "Engine initialisation failed.");
            }

            // Once game data is in, rescan: only mods analysed without it (different fingerprint) are redone.
            await gameDataTask.ConfigureAwait(false);
            if (gameData.Current is not null && engine.GetHealth().State is EngineHealthState.Ready or EngineHealthState.Degraded)
                await sync.FullSyncAsync().ConfigureAwait(false);
        });
    }

    private void OnFrameworkUpdate(IFramework _) => capture.Tick();

    /// <summary>Wardrobe's windows are not drawn while a screenshot hides them (their state is kept); the countdown always is.</summary>
    private void DrawUi()
    {
        DalamudCaptureHost.MainViewportId = Dalamud.Bindings.ImGui.ImGui.GetMainViewport().ID;
        DalamudCaptureHost.MainViewportSize = Dalamud.Bindings.ImGui.ImGui.GetMainViewport().Size;
        DalamudCaptureHost.MainViewportPos = Dalamud.Bindings.ImGui.ImGui.GetMainViewport().Pos;
        if (!capture.HidesWardrobe)
            windows.Draw();
        screenshots.DrawOverlay();
    }

    public void Dispose()
    {
        framework.Update -= OnFrameworkUpdate;
        capture.Dispose(); // puts the HUD back if a screenshot was running
        pi.UiBuilder.Draw -= DrawUi;
        pi.UiBuilder.OpenMainUi -= mainWindow.Toggle;
        commands.RemoveHandler(Command);
        commands.RemoveHandler(OutfitsCommand);
        windows.RemoveAllWindows();
        services.Dispose(); // disposes engine (event unsubscription) and library service
    }
}
