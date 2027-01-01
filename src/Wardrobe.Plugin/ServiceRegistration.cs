using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Microsoft.Extensions.DependencyInjection;
using Wardrobe.Contracts.Automation;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Equipment;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Imports;
using Wardrobe.Contracts.Library;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Contracts.Priority;
using Wardrobe.Contracts.Profiles;
using Wardrobe.Contracts.Reassignment;
using Wardrobe.Core.Automation;
using Wardrobe.Core.Engine;
using Wardrobe.Core.Equipment;
using Wardrobe.Core.GameData;
using Wardrobe.Core.Imports;
using Wardrobe.Core.Library;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Priority;
using Wardrobe.Core.Profiles;
using Wardrobe.Core.Reassignment;
using Wardrobe.Database;
using Wardrobe.Engine.Penumbra;
using Wardrobe.Core.NativeLook;
using Wardrobe.GameData;
using Wardrobe.Integrations.Glamourer;
using Wardrobe.UI;

namespace Wardrobe.Plugin;

/// <summary>
/// Wardrobe's service registrations, one method per feature. All singletons; the composition root (<see cref="Plugin"/>) calls them
/// and builds the provider. Dalamud services are passed in where a factory needs them.
/// </summary>
internal static class ServiceRegistration
{
    public static IServiceCollection AddWardrobeEngine(this IServiceCollection services, IDalamudPluginInterface pi, IFramework framework, IPluginLog log)
        => services
            .AddSingleton(pi)
            .AddSingleton(framework)
            .AddSingleton(log)
            .AddSingleton<IGameThreadDispatcher, FrameworkDispatcher>()
            .AddSingleton(_ => new EngineModeController(EngineMode.PenumbraCompatibility))
            .AddSingleton<IModEngine, PenumbraEngine>();

    public static IServiceCollection AddWardrobeLibrary(this IServiceCollection services, IDalamudPluginInterface pi, IDataManager dataManager)
        => services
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
            .AddSingleton<CustomCategories>()
            .AddSingleton<ILibraryReportStore, SqliteReportStore>()
            .AddSingleton<LibraryReportService>()
            .AddSingleton<ModNavigationService>();

    public static IServiceCollection AddWardrobeImports(this IServiceCollection services, INotificationManager notifications, IPluginLog log)
        => services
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
                Path.Combine(Path.GetTempPath(), "Wardrobe", "staging")));

    public static IServiceCollection AddWardrobePriority(this IServiceCollection services)
        => services
            .AddSingleton<IPriorityStore, SqlitePriorityStore>()
            .AddSingleton(sp => new SmartPriorityService(sp.GetRequiredService<IModEngine>(), sp.GetRequiredService<ModLibraryService>(),
                sp.GetRequiredService<IPriorityStore>(), sp.GetRequiredService<ISettingsStore>()))
            .AddSingleton<Wardrobe.Core.Options.ModOptionsService>();

    public static IServiceCollection AddWardrobeEquipment(this IServiceCollection services)
        => services
            .AddSingleton<IReservationStore, SqliteReservationStore>()
            .AddSingleton<EquipmentService>();

    public static IServiceCollection AddWardrobeReassignment(this IServiceCollection services, IDalamudPluginInterface pi, IDataManager dataManager)
        => services
            .AddSingleton<IGameFileSource>(_ => new DalamudGameFileSource(dataManager))
            .AddSingleton<GameTables>()
            .AddSingleton<IReassignmentStore, SqliteReassignmentStore>()
            .AddSingleton(sp => new ReassignmentService(sp.GetRequiredService<IModEngine>(), sp.GetRequiredService<GameTables>(),
                sp.GetRequiredService<GameDataHolder>(), sp.GetRequiredService<CategoryIndex>(), sp.GetRequiredService<IReassignmentStore>(),
                sp.GetRequiredService<IGlamourerBridge>(), Path.Combine(pi.ConfigDirectory.FullName, "reassignments"), sp.GetRequiredService<ICurrentCharacterSource>()));

    public static IServiceCollection AddWardrobeOutfits(this IServiceCollection services, IDalamudPluginInterface pi, IPlayerState playerState, IObjectTable objectTable,
        IClientState clientState)
        => services
            .AddSingleton<IOutfitStore, SqliteOutfitStore>()
            .AddSingleton<IProfileStore, SqliteProfileStore>()
            .AddSingleton<ICurrentCharacterSource>(sp => new DalamudCurrentCharacter(playerState, sp.GetRequiredService<IGameThreadDispatcher>()))
            .AddSingleton<ProfileService>()
            .AddSingleton(objectTable)
            .AddSingleton(clientState)
            .AddSingleton<IGlamourerBridge, GlamourerBridge>()
            .AddSingleton<IWeaponGame>(sp => new WeaponGame(objectTable, clientState, sp.GetRequiredService<IFramework>()))
            .AddSingleton(sp => new HideWeapon(sp.GetRequiredService<IWeaponGame>(), sp.GetRequiredService<ISettingsStore>()))
            // Optional appearance integrations: each reports itself unavailable when its plugin is missing; Wardrobe works without them.
            .AddSingleton<IBodyScaleBridge, CustomizePlusBridge>()
            .AddSingleton<IHeelsBridge, SimpleHeelsBridge>()
            .AddSingleton(sp => new ExternalAppearanceService(sp.GetRequiredService<IBodyScaleBridge>(), sp.GetRequiredService<IHeelsBridge>(),
                sp.GetRequiredService<ICurrentCharacterSource>()))
            .AddSingleton(sp => new AppearanceDetector(sp.GetRequiredService<IModEngine>(), sp.GetRequiredService<ModLibraryService>(), sp.GetRequiredService<SmartPriorityService>()))
            .AddSingleton(sp => new AlwaysWorn(sp.GetRequiredService<ISettingsStore>(), sp.GetRequiredService<IGlamourerBridge>()))
            .AddSingleton(sp => new OutfitService(sp.GetRequiredService<IModEngine>(), sp.GetRequiredService<ModLibraryService>(), sp.GetRequiredService<CategoryIndex>(),
                sp.GetRequiredService<IOutfitStore>(), sp.GetRequiredService<IGlamourerBridge>(), sp.GetRequiredService<SmartPriorityService>(),
                sp.GetRequiredService<ProfileService>(), sp.GetRequiredService<AppearanceDetector>(), sp.GetRequiredService<ExternalAppearanceService>(),
                sp.GetRequiredService<ICurrentCharacterSource>(), sp.GetRequiredService<AlwaysWorn>()))
            .AddSingleton(sp => new WearService(sp.GetRequiredService<IGlamourerBridge>(), sp.GetRequiredService<ICurrentCharacterSource>(), sp.GetRequiredService<OutfitService>(),
                sp.GetRequiredService<SmartPriorityService>()))
            .AddSingleton(_ => new OutfitImages(Path.Combine(pi.ConfigDirectory.FullName, "outfit-images")))
            .AddSingleton<Wardrobe.Core.Outfits.OutfitFamilies>()
            .AddSingleton<OutfitDeleter>();

    public static IServiceCollection AddWardrobeAutomation(this IServiceCollection services, IDalamudPluginInterface pi, IFramework framework, IDataManager dataManager,
        IClientState clientState, ICondition condition, IPlayerState playerState, IObjectTable objectTable)
        => services
            .AddSingleton<IAutomationStore, SqliteAutomationStore>()
            .AddSingleton<IJobCatalog>(_ => new DalamudJobCatalog(dataManager))
            .AddSingleton<IGameStateSource>(_ => new DalamudGameState(clientState, condition, playerState, objectTable, framework))
            .AddSingleton<IGlamourerAutomationSource>(_ => new GlamourerAutomationFile(pi))
            .AddSingleton(sp => new AutomationService(sp.GetRequiredService<IAutomationStore>(), sp.GetRequiredService<ISettingsStore>(),
                sp.GetRequiredService<OutfitService>(), sp.GetRequiredService<ProfileService>(), sp.GetRequiredService<IGameStateSource>(),
                sp.GetRequiredService<IJobCatalog>(), sp.GetRequiredService<IGlamourerBridge>(), sp.GetRequiredService<IGlamourerAutomationSource>(),
                sp.GetRequiredService<IUserNotifier>()))
            .AddSingleton(sp => new AutomationPump(framework, sp.GetRequiredService<AutomationService>()));

    public static IServiceCollection AddWardrobeImaging(this IServiceCollection services, IDalamudPluginInterface pi, IPluginLog log, ITextureProvider textures,
        ITextureReadbackProvider textureReadback, IGameGui gameGui, IKeyState keyState, IObjectTable objectTable)
        => services
            .AddSingleton(sp => new PictureRenderer(sp.GetRequiredService<OutfitImages>(), textures, textureReadback))
            .AddSingleton(_ => new Wardrobe.Core.Imaging.ModelDownloader(Path.Combine(pi.ConfigDirectory.FullName, "models")))
            .AddSingleton<Wardrobe.Core.Imaging.ISegmenter>(sp => new Wardrobe.Segmentation.OnnxSegmenter(sp.GetRequiredService<Wardrobe.Core.Imaging.ModelDownloader>(),
                pi.AssemblyLocation.DirectoryName ?? AppContext.BaseDirectory, m => log.Info(m)))
            .AddSingleton<BackgroundRemover>()
            .AddSingleton<Wardrobe.Core.Studio.StudioService>()
            .AddSingleton<ICaptureHost>(sp => new DalamudCaptureHost(textures, textureReadback, gameGui, keyState, sp.GetRequiredService<IGameStateSource>(),
                sp.GetRequiredService<OutfitImages>(), objectTable))
            .AddSingleton(sp => new ScreenshotCapture(sp.GetRequiredService<ICaptureHost>()))
            .AddSingleton<ScreenshotTaker>()
            .AddSingleton<OutfitPictures>()
            .AddSingleton<PortraitBatch>();

    public static IServiceCollection AddWardrobeUi(this IServiceCollection services, ITextureProvider textures, ICommandManager commands)
        => services
            .AddSingleton(textures)
            .AddSingleton(commands)
            .AddSingleton<CorrectionWindow>()
            .AddSingleton<ImportsTab>()
            .AddSingleton<PenumbraLinks>()
            .AddSingleton<ModThumbnails>()
            .AddSingleton<ModGridView>()
            .AddSingleton<SmartPriorityUi>()
            .AddSingleton<ConflictsTab>()
            .AddSingleton<EquipmentTab>()
            .AddSingleton<ReassignmentWindow>()
            .AddSingleton<ModOptionsUi>()
            .AddSingleton<ModInspector>()
            .AddSingleton<ItemsTab>()
            .AddSingleton<SaveOutfitWindow>()
            .AddSingleton<ImportDesignsWindow>()
            .AddSingleton<ScreenshotEditorWindow>()
            .AddSingleton<AutomateOutfitWindow>()
            .AddSingleton<AutomationWindow>()
            .AddSingleton<StudioWindow>()
            .AddSingleton<ManageVariantsWindow>()
            .AddSingleton<OutfitsTab>()
            .AddSingleton<LibraryNavigator>()
            .AddSingleton<PanelLayout>()
            .AddSingleton<MainWindow>()
            .AddSingleton<WhatsNewWindow>();
}
