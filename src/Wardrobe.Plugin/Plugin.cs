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
            .AddSingleton(pi)
            .AddSingleton(framework)
            .AddSingleton(log)
            .AddSingleton<IGameThreadDispatcher, FrameworkDispatcher>()
            .AddSingleton(_ => new EngineModeController(EngineMode.PenumbraCompatibility))
            .AddSingleton<IModEngine, PenumbraEngine>()
            .AddSingleton(_ => new WardrobeDatabase(Path.Combine(pi.ConfigDirectory.FullName, "wardrobe.db")))
            .AddSingleton<IStorageDiagnostics>(sp => sp.GetRequiredService<WardrobeDatabase>())
            .AddSingleton<ILibraryStore, SqliteLibraryStore>()
            .AddSingleton<ModLibraryService>()
            .AddSingleton<IGameDataSource>(_ => new DalamudGameDataSource(dataManager))
            .AddSingleton(sp => new GameDataHolder(sp.GetRequiredService<IGameDataSource>()))
            .AddSingleton(sp => new LibraryIndexer(sp.GetRequiredService<IModEngine>(), sp.GetRequiredService<ILibraryStore>(), sp.GetRequiredService<GameDataHolder>()))
            .AddSingleton<LibrarySyncService>()
            .AddSingleton<IUserEditStore, SqliteUserEditStore>()
            .AddSingleton(sp => new CategoryIndex(sp.GetRequiredService<ILibraryStore>(), sp.GetRequiredService<LibrarySyncService>(), sp.GetRequiredService<IUserEditStore>()))
            .AddSingleton<ModCorrections>()
            .AddSingleton<ILibraryReportStore, SqliteReportStore>()
            .AddSingleton<LibraryReportService>()
            .AddSingleton<SqliteImportStore>()
            .AddSingleton<IImportHistoryStore>(sp => sp.GetRequiredService<SqliteImportStore>())
            .AddSingleton<ISettingsStore>(sp => sp.GetRequiredService<SqliteImportStore>())
            .AddSingleton<IExternalImportWatcher, PenumbraWatcherSettings>()
            .AddSingleton(sp => new DownloadWatcher(
                sp.GetRequiredService<IImportHistoryStore>(), sp.GetRequiredService<ISettingsStore>(),
                sp.GetRequiredService<IExternalImportWatcher>(), KnownFolders.Downloads))
            .AddSingleton<IUserNotifier>(_ => new DalamudNotifier(notifications, log))
            .AddSingleton(sp => new ImportQueue(
                sp.GetRequiredService<IModEngine>(), sp.GetRequiredService<DownloadWatcher>(), sp.GetRequiredService<IImportHistoryStore>(),
                sp.GetRequiredService<ISettingsStore>(), sp.GetRequiredService<ModLibraryService>(), sp.GetRequiredService<IUserNotifier>(),
                Path.Combine(Path.GetTempPath(), "Wardrobe", "staging")))
            .AddSingleton<CorrectionWindow>()
            .AddSingleton<ImportsTab>()
            .AddSingleton(textures)
            .AddSingleton<ModThumbnails>()
            .AddSingleton<ModGridView>()
            .AddSingleton<IPriorityStore, SqlitePriorityStore>()
            .AddSingleton(sp => new SmartPriorityService(sp.GetRequiredService<IModEngine>(), sp.GetRequiredService<ModLibraryService>(),
                sp.GetRequiredService<IPriorityStore>(), sp.GetRequiredService<ISettingsStore>()))
            .AddSingleton<SmartPriorityUi>()
            .AddSingleton<ConflictsTab>()
            .AddSingleton<IReservationStore, SqliteReservationStore>()
            .AddSingleton<EquipmentService>()
            .AddSingleton<EquipmentTab>()
            .AddSingleton<IGameFileSource>(_ => new DalamudGameFileSource(dataManager))
            .AddSingleton<GameTables>()
            .AddSingleton<IReassignmentStore, SqliteReassignmentStore>()
            .AddSingleton(sp => new ReassignmentService(sp.GetRequiredService<IModEngine>(), sp.GetRequiredService<GameTables>(),
                sp.GetRequiredService<GameDataHolder>(), sp.GetRequiredService<CategoryIndex>(), sp.GetRequiredService<IReassignmentStore>(),
                sp.GetRequiredService<IGlamourerBridge>(), Path.Combine(pi.ConfigDirectory.FullName, "reassignments")))
            .AddSingleton<ReassignmentWindow>()
            .AddSingleton<ModInspector>()
            .AddSingleton<ItemsTab>()
            .AddSingleton<IOutfitStore, SqliteOutfitStore>()
            .AddSingleton<IProfileStore, SqliteProfileStore>()
            .AddSingleton<ICurrentCharacterSource>(sp => new DalamudCurrentCharacter(playerState, sp.GetRequiredService<IGameThreadDispatcher>()))
            .AddSingleton<ProfileService>()
            .AddSingleton(objectTable)
            .AddSingleton<IGlamourerBridge, GlamourerBridge>()
            .AddSingleton<OutfitService>()
            .AddSingleton(_ => new OutfitImages(Path.Combine(pi.ConfigDirectory.FullName, "outfit-images")))
            .AddSingleton<SaveOutfitWindow>()
            .AddSingleton<ImportDesignsWindow>()
            .AddSingleton<IAutomationStore, SqliteAutomationStore>()
            .AddSingleton<IJobCatalog>(_ => new DalamudJobCatalog(dataManager))
            .AddSingleton<IGameStateSource>(_ => new DalamudGameState(clientState, condition, playerState, objectTable, framework))
            .AddSingleton<IGlamourerAutomationSource>(_ => new GlamourerAutomationFile(pi))
            .AddSingleton(sp => new AutomationService(sp.GetRequiredService<IAutomationStore>(), sp.GetRequiredService<ISettingsStore>(),
                sp.GetRequiredService<OutfitService>(), sp.GetRequiredService<ProfileService>(), sp.GetRequiredService<IGameStateSource>(),
                sp.GetRequiredService<IJobCatalog>(), sp.GetRequiredService<IGlamourerBridge>(), sp.GetRequiredService<IGlamourerAutomationSource>(),
                sp.GetRequiredService<IUserNotifier>()))
            .AddSingleton(sp => new AutomationPump(framework, sp.GetRequiredService<AutomationService>()))
            .AddSingleton(sp => new PictureRenderer(sp.GetRequiredService<OutfitImages>(), textures, textureReadback))
            .AddSingleton<ScreenshotEditorWindow>()
            .AddSingleton<ICaptureHost>(sp => new DalamudCaptureHost(textures, textureReadback, gameGui, keyState, sp.GetRequiredService<IGameStateSource>(),
                sp.GetRequiredService<OutfitImages>()))
            .AddSingleton(sp => new ScreenshotCapture(sp.GetRequiredService<ICaptureHost>()))
            .AddSingleton<ScreenshotTaker>()
            .AddSingleton<OutfitPictures>()
            .AddSingleton<AutomateOutfitWindow>()
            .AddSingleton<AutomationWindow>()
            .AddSingleton<OutfitsTab>()
            .AddSingleton<LibraryNavigator>()
            .AddSingleton<PanelLayout>()
            .AddSingleton<MainWindow>()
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
        services.GetRequiredService<AutomationPump>();

        commands.AddHandler(Command, new CommandInfo((_, _) => mainWindow.Toggle())
        {
            HelpMessage = "Open the Wardrobe window.",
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
                try
                {
                    await services.GetRequiredService<DownloadWatcher>().StartAsync().ConfigureAwait(false);
                    await services.GetRequiredService<ImportQueue>().StartAsync().ConfigureAwait(false);
                    await services.GetRequiredService<SmartPriorityService>().LoadSettingsAsync().ConfigureAwait(false);
                    await services.GetRequiredService<ProfileService>().ReloadAsync().ConfigureAwait(false);
                    await services.GetRequiredService<AutomationService>().LoadAsync().ConfigureAwait(false);
                }
                catch (Exception ex) { log.Warning(ex, "Could not start the download watcher."); }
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
        windows.RemoveAllWindows();
        services.Dispose(); // disposes engine (event unsubscription) and library service
    }
}
