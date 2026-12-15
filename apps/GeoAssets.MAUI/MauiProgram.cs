using GeoAssets.Shared.Localization;
using GeoAssets.Shared.Services.FeatureActions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Navigation;
using GeoAssets.Core.Plugins;
using GeoAssets.Core.Services;
using GeoAssets.Core.Providers;
using GeoAssets.Core.Rendering;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization.Services;
using GeoAssets.IpBilling.UI.Navigation;
using GeoAssets.MAUI.Extensions;
using GeoAssets.MAUI.Navigation;
using GeoAssets.MAUI.Services.Identity;
using GeoAssets.MAUI.Services.Localization;
using GeoAssets.MAUI.Services.Evidence;
using GeoAssets.MAUI.Services.FieldWork;
using GeoAssets.MAUI.Services.Offline;
using GeoAssets.NeutralOperator.Rest;
using GeoAssets.NeutralOperator.UI;
using GeoAssets.NeutralOperator.UI.Navigation;
using GeoAssets.Provider.PMTiles;
using GeoAssets.Provider.PMTiles.Packs;
using GeoAssets.Provider.Rest;
using GeoAssets.MAUI.Services;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Navigation;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.Evidence;
using GeoAssets.NeutralOperator.UI.Services.FieldWork;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Services.Observability;
using GeoAssets.Shared.Services.Offline;
using GeoAssets.Shared.Services.OrderDetail;
using GeoAssets.Shared.Services.Rendering;
using GeoAssets.Workflow;
using GeoAssets.Workflow.Rest;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
#if IOS
using Microsoft.Maui.LifecycleEvents;
#endif

namespace GeoAssets.MAUI;

internal static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
            });

        // Embedded appsettings.json, then the git-ignored appsettings.Local.json, then a build's profile (XD01-656)
        builder.Configuration.AddEmbeddedJsonResources(
            typeof(MauiProgram).Assembly,
            MauiEmbeddedSettings.AppSettingsResourceName,
            MauiEmbeddedSettings.LocalAppSettingsResourceName,
            MauiEmbeddedSettings.ProfileAppSettingsResourceName);

        // AddMauiBlazorWebView() is annotated supported from Android API 23 — matching this
        // project's own AndroidMinSdkVersion (GeoAssets.MAUI.csproj) — while CA1416 reads the
        // net10.0-android TFM's default platform-version floor (API 21) unless the call is
        // flow-guarded by a version check the analyzer recognizes (a runtime-value disjunction
        // like "!IsAndroid() || IsAndroidVersionAtLeast(23)" is NOT recognized; it must be the
        // bare "if (IsAndroidVersionAtLeast(n))" shape). That shape would always evaluate false
        // on iOS/MacCatalyst/Windows at runtime, silently skipping registration there — so the
        // guard is scoped to the Android compile only via #if ANDROID (a MAUI SDK-defined
        // preprocessor symbol), leaving the other TFMs' call unguarded exactly as before. This
        // replaces a prior #pragma warning disable CA1416 with the documented fix instead of a
        // suppression; CA1416 did not fire on this call for any other TFM.
#if ANDROID
        if (OperatingSystem.IsAndroidVersionAtLeast(23))
        {
            builder.Services.AddMauiBlazorWebView();
        }
#else
        builder.Services.AddMauiBlazorWebView();
#endif

#if IOS
        AddSceneSignInCallback(builder);
#endif

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
        // XD01-403: the scopes each request's token was granted (MsalAuthorizationHandler), at Debug.
        builder.Logging.AddFilter(typeof(MsalAuthorizationHandler).FullName, LogLevel.Debug);
#endif

        AddCrossCuttingServices(builder);
        AddAuthentication(builder);
        AddIdentityAuthorization(builder);
        AddServiceOrderWorkflow(builder);
        AddAssetsAndMap(builder);
        AddOfflineSync(builder);
        AddEvidenceCapture(builder);
        AddPoleCensus(builder);

        // XD01-476: what the shared MainLayout (the map page's), its top bar and its sidebar panels inject beyond the above.
        builder.Services.AddMauiMainLayoutServices();

        return builder.Build();
    }

#if IOS
    // XD01-461: under the UIScene life cycle the sign-in callback URL reaches the scene, not AppDelegate.OpenUrl (XD01-52).
    private static void AddSceneSignInCallback(MauiAppBuilder builder) =>
        builder.ConfigureLifecycleEvents(events => events.AddiOS(ios => ios.SceneOpenUrl((_, urlContexts) =>
        {
            foreach (var context in urlContexts)
                Microsoft.Identity.Client.AuthenticationContinuationHelper.SetAuthenticationContinuationEventArgs(context.Url);
            return false;
        })));

#endif
    /// <summary>
    /// Observability (XD01-43): wrapped with the same Observable* decorators as
    /// apps/GeoAssets.Web/Program.cs, giving MAUI the same import/render/repository-timing
    /// telemetry Blazor Web already has. Deliberately NOT wired to AddGeoAssetsObservability
    /// (GeoAssets.Infrastructure.Observability) or an OTLP exporter here:
    ///   - That extension is ASP.NET Core-oriented (FrameworkReference on
    ///     Microsoft.AspNetCore.App, ASP.NET Core request instrumentation, a /healthz
    ///     endpoint) — none of it applies to a MAUI client, which hosts no HTTP server.
    ///   - A mobile/desktop app is a distributed binary an end user's device — unlike
    ///     GeoAssets.Server, a vendor OTLP endpoint/API-key credential embedded in it can be
    ///     extracted by decompiling the package. The safe pattern for client telemetry is
    ///     proxying through a trusted backend, not exporting directly from the client; that's
    ///     a separate, larger design (out of scope here).
    /// The decorators below are safe with no exporter at all — ImportDiagnostics'
    /// ActivitySource/Meter are zero-cost no-ops with nothing listening, exactly like
    /// Blazor Web before OTel is wired up client-side.
    /// </summary>
    private static void AddCrossCuttingServices(MauiAppBuilder builder)
    {
        builder.Services.AddSingleton(TimeProvider.System);
        // XD01-646: the pages holding unsaved input, which the Back key asks about before leaving them.
        builder.Services.AddSingleton<GeoAssets.MAUI.Services.Navigation.UnsavedInputGuard>();
        builder.Services.AddSingleton<IProviderPool, ProviderPool>();

        // The copyable ID badges copy to the platform clipboard (XD01-681); registered before
        // AddGeoAssetsPanelState, whose browser clipboard is only a fallback.
        builder.Services.AddSingleton<IClipboardService>(_ => new MauiClipboardService(Clipboard.Default));

        // The map tool bar's remembered choices live in the app's preferences (XD01-687); registered before
        // AddGeoAssetsPanelState, whose browser local-storage store is only a fallback.
        builder.Services.AddSingleton<IMapToolPreferenceStore>(_ => new MauiMapToolPreferenceStore(Preferences.Default));

        // Cross-cutting panel state (XD01-82/83) — same self-sufficient-DI wiring as
        // apps/GeoAssets.Web/Program.cs (XD01-84).
        builder.Services.AddGeoAssetsPanelState();
        builder.Services.AddScoped<ProviderConnectionMapRenderer>();
        builder.Services.AddProviderMapLayerRenderers();

        // Left-nav menu (XD01-79/85) — same wiring as apps/GeoAssets.Web/Program.cs, the vertical
        // UI libraries' items included (XD01-378). NavMenu tolerates the absence of
        // IGeoAuthorizationService (not registered here), so this alone is enough for MAUI to render
        // the same items minus anything permission-gated.
        // XD01-464: this app's own items too — Offline maps (OfflinePacksMenuItem), the stored packs' manager.
        builder.Services.AddGeoAssetsNavigation(
            typeof(OverviewMenuItem).Assembly,
            typeof(IspTenantPortalMenuItem).Assembly,
            typeof(AdminIpBillingMunicipiosMenuItem).Assembly,
            typeof(OfflinePacksMenuItem).Assembly);
    }

    /// <summary>
    /// XD01-52: MSAL.NET public-client flow, provider-agnostic seam per XD01-48 — see
    /// EntraCiamMauiAuthenticationProvider.
    /// </summary>
    private static void AddAuthentication(MauiAppBuilder builder)
    {
        builder.Services.AddAuthorizationCore();
        builder.Services.AddGeoAssetsMauiAuthentication(builder.Configuration);
        builder.Services.AddScoped<MauiMsalAuthenticationStateProvider>();
        builder.Services.AddScoped<AuthenticationStateProvider>(
            sp => sp.GetRequiredService<MauiMsalAuthenticationStateProvider>());
        // XD01-639: the user's organization is the kernel's answer (IGeoAuthorizationService, below) when the token has
        // none, remembered on the device for offline use.
        builder.Services.AddSingleton(_ => new CallerOrganizationStore(FileSystem.AppDataDirectory));
        builder.Services.AddScoped<ICurrentUserAccessor>(sp => new MauiCurrentUserAccessor(
            sp.GetRequiredService<AuthenticationStateProvider>(),
            sp.GetService<IGeoAuthorizationService>(),
            sp.GetRequiredService<CallerOrganizationStore>(),
            sp.GetService<ClaimMapping>()));
        builder.Services.AddScoped<IAuthNavigationService, MauiAuthNavigationService>();

        // Which scope each "GeoAssetsServer" request's token carries (XD01-397): GeoAssetsServer:ApiScope, or a
        // GeoAssetsServer:RouteScopes entry's for a request under that route on the gateway.
        var geoAssetsServerBaseUrl = builder.Configuration["GeoAssetsServer:BaseUrl"]
            ?? throw new InvalidOperationException("GeoAssetsServer:BaseUrl is not configured.");
        builder.Services.AddSingleton(ApiScopeRoutes.FromConfiguration(
            builder.Configuration.GetSection("GeoAssetsServer"), new Uri(geoAssetsServerBaseUrl, UriKind.Absolute)));

        // Attaches a silently-acquired bearer token to the "GeoAssetsServer" named HttpClient —
        // see MsalAuthorizationHandler's doc comment. Identity authorization and the Service
        // Order workflow (both below) are this client's first real callers (XD01-24).
        builder.Services.AddTransient<MsalAuthorizationHandler>();
        builder.Services.AddHttpClient("GeoAssetsServer")
            .AddHttpMessageHandler<MsalAuthorizationHandler>();

        // The token the map fetches WMS tiles from GeoAssetsServer:BaseUrl with (XD01-96), acquired like
        // MsalAuthorizationHandler's; a WMS server elsewhere gets none. Replaces AddGeoAssetsPanelState's fallback.
        builder.Services.AddScoped<IMapTileAccessProvider, MsalMapTileAccessProvider>();
    }

    /// <summary>
    /// Identity authorization — REST-backed against GeoAssets.Server, same shape as
    /// apps/GeoAssets.Web/Extensions/GeoIdentityRestExtensions.AddGeoIdentityRest, but only
    /// the one piece WorkflowPrincipalFactory actually needs — see
    /// RestGeoAuthorizationService's doc comment for why this is a small duplicated copy
    /// instead of a shared registration (XD01-24). Also registers the localization (XD01-647) alongside it.
    /// </summary>
    private static void AddIdentityAuthorization(MauiAppBuilder builder)
    {
        var geoAssetsServerBaseUrl = builder.Configuration["GeoAssetsServer:BaseUrl"]
            ?? throw new InvalidOperationException("GeoAssetsServer:BaseUrl is not configured.");
        builder.Services.AddScoped<IGeoAuthorizationService>(sp =>
        {
            var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("GeoAssetsServer");
            client.BaseAddress = new Uri(geoAssetsServerBaseUrl.TrimEnd('/') + "/api/identity/");
            return new RestGeoAuthorizationService(client);
        });

        // XD01-260: pole census's "pole lookup via IGeoCoreClient.GetFeatureByIdAsync" AC —
        // same Core GeoAssets Server this host already talks to for everything else.
        builder.Services.AddGeoCoreRestClient(geoAssetsServerBaseUrl.TrimEnd('/') + "/api/geoassets");
        // Its requests go through the named client "GeoAssetsServer:default" (FederatedGeoCoreClientResolver), not
        // "GeoAssetsServer", and this host has no service-caller token provider (what the server hosts authenticate it
        // with): give it the signed-in user's token too, or the kernel answers 401 and the pole never loads (XD01-626).
        builder.Services.AddHttpClient("GeoAssetsServer:default")
            .AddHttpMessageHandler<MsalAuthorizationHandler>();

        // The map context menu's feature actions (XD01-370) — the same server, the same token-carrying client.
        builder.Services.AddFeatureActionsRest(geoAssetsServerBaseUrl);

        // Localization (XD01-647): the Web's translation files, embedded in GeoAssets.Shared; the culture is the user's choice,
        // else the device's (as it was at start-up), else Spanish, as on the Web. WebApp initializes it once at start-up.
        var deviceCulture = System.Globalization.CultureInfo.CurrentUICulture;
        builder.Services.Configure<LocalizationOptions>(opts =>
        {
            opts.DefaultCulture = "es";
            opts.SupportedCultures = ["es", "en", "pt"];
        });
        builder.Services.AddSingleton<ICulturePreferenceStore, PreferencesCulturePreferenceStore>();
        builder.Services.AddSingleton(sp => new DeviceCultureService(
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<LocalizationOptions>>(),
            sp.GetRequiredService<ICulturePreferenceStore>(),
            () => deviceCulture));
        builder.Services.AddSingleton<ICultureService>(sp => sp.GetRequiredService<DeviceCultureService>());
        builder.Services.AddSingleton<IJsonStringLocalizer, EmbeddedJsonStringLocalizer>();
    }

    /// <summary>
    /// Service Order workflow — REST-backed via GeoAssets.Server, same pattern as
    /// apps/GeoAssets.Web/Program.cs (XD01-24, XD01-8 originally for Web).
    /// </summary>
    private static void AddServiceOrderWorkflow(MauiAppBuilder builder)
    {
        // XD01-378: the server's order types, its code-registered shared-use types among them,
        // are loaded at startup by OrderTypeCatalogLoader (App.xaml.cs) — the client registers no
        // vertical's types of its own.
        builder.Services.AddOrderTypeRegistry();
        builder.Services.AddSingleton<OrderTypeCatalogLoader>();

        // XD01-384: through the gateway, routed by the kernel registry's order-type descriptors — same as
        // apps/GeoAssets.Web/Program.cs, so OrderTypeCatalogLoader also learns the order types a vertical's own host serves.
        var serviceOrdersApiBaseUrl = builder.Configuration["ServiceOrders:ApiBaseUrl"]
            ?? throw new InvalidOperationException("ServiceOrders:ApiBaseUrl is not configured.");
        builder.Services.AddDescriptorRoutedWorkflowRest(serviceOrdersApiBaseUrl);
        // XD01-388: the NeutralOperator vertical's ports and problem codes over that routing — same as apps/GeoAssets.Web/Program.cs.
        builder.Services.AddDescriptorRoutedNeutralOperatorRest();

        builder.Services.AddServiceOrderRules();
        builder.Services.AddScoped<WorkflowPrincipalFactory>();
        // XD01-329: the shared Service Orders page reads cross-organization entitlements; this app has no source of them
        // yet, so its views stay as they were.
        builder.Services.AddSingleton<ICrossOrgEntitlementsService, NoCrossOrgEntitlementsService>();

        // The order detail's vertical panels and dispatch dialogs (XD01-378) — same wiring as
        // apps/GeoAssets.Web/Program.cs.
        builder.Services.AddOrderDetailPanels();
        builder.Services.AddNeutralOperatorUi();
    }

    private static void AddAssetsAndMap(MauiAppBuilder builder)
    {
        // Provider plugins (XD01-428, ADR-002 D2) — the bundled REST and PMTiles (offline map packs, XD01-438) modules,
        // named here so the trimmer keeps them, discovered for the mobile/desktop host, with the plugin registry. The
        // packs a user picks are imported into the app's data folder (read offline and across restarts), and their tiles
        // read through the SQLCipher tile cache registered as ITileCache in AddOfflineSync.
        builder.Services.AddDiscoveredProviderPlugins(
            builder.Configuration,
            ProviderHostTargets.MobileDesktop,
            new StaticAssemblyPluginSource()
                .Add<RestProviderPluginModule>()
                .Add<PMTilesProviderPluginModule>());
        // XD01-465: a pack larger than OfflinePacks:LargePackWarningMegabytes (1024 by default) is imported only once the
        // user, warned of its size, presses Connect again.
        builder.Services.AddPMTilesPackStorage(
            Path.Combine(FileSystem.AppDataDirectory, "offline-packs"),
            builder.Configuration.GetValue<long?>("OfflinePacks:LargePackWarningMegabytes") is { } megabytes
                ? megabytes * 1024 * 1024
                : PMTilesPackStorage.DefaultLargePackBytes);

        builder.Services.AddSingleton<ActiveAssetProvider>();
        builder.Services.AddSingleton<IAssetProvider>(sp => new ObservableAssetProvider(
            new ValidatingAssetProvider(sp.GetRequiredService<ActiveAssetProvider>()),
            sp.GetRequiredService<ILogger<ObservableAssetProvider>>(),
            sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<FeatureRenderPipeline>();
        builder.Services.AddScoped<IStorageService, FileStorageService>();
        builder.Services.AddScoped<INativeFilePicker, MauiNativeFilePicker>();
        builder.Services.Configure<MapInteropOptions>(
            builder.Configuration.GetSection("MapInterop"));
        builder.Services.AddScoped<MapInteropService>();
        // XD01-509: where a marker icon may come from — the legend and the style drawer follow the map's rule.
        builder.Services.AddScoped(sp => new MarkerIconOrigins(
            sp.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<MapInteropOptions>>(),
            sp.GetService<GeoAssets.Identity.Authentication.ApiScopeRoutes>()));
        builder.Services.AddScoped(sp => new ObservableMapInterop(
            sp.GetRequiredService<MapInteropService>(),
            sp.GetRequiredService<MapInteropService>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<MapInteropOptions>>().Value.RenderMode,
            sp.GetRequiredService<ILogger<ObservableMapInterop>>(),
            sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddScoped<IMapInterop>(sp => sp.GetRequiredService<ObservableMapInterop>());
        builder.Services.AddScoped<IMapSelectionInterop>(sp => sp.GetRequiredService<ObservableMapInterop>());
        // XD01-465: raster offline map packs drawn as a basemap, their tiles read from the pack as blob: URLs.
        builder.Services.AddScoped<IMapLocalTileLayerInterop>(sp => sp.GetRequiredService<MapInteropService>());
        // XD01-460: MapInterop:RenderMode = MapLibre (Leaflet stays the default, unchanged).
        builder.Services.AddMauiMapLibreMode(builder.Configuration);

        // XD01-642: "Pole census" in the map's context menu on a pole.
        builder.Services.AddScoped<IFeatureLinkProvider, PoleCensusFeatureLinkProvider>();
        builder.Services.AddScoped<AssetService>();
        builder.Services.AddScoped<IAssetService>(sp => new ObservableAssetService(
            sp.GetRequiredService<AssetService>(),
            sp.GetRequiredService<ILogger<ObservableAssetService>>(),
            sp.GetRequiredService<TimeProvider>()));
    }

    /// <summary>
    /// Offline-first scaffolding for contractor field crews (XD01-243): SQLCipher-encrypted
    /// local stores (<see cref="SqliteLocalServiceOrderStore"/> and friends) registered here
    /// since they're MAUI-only/platform-specific, then layered under <see cref="MauiSyncGateway"/>
    /// via <see cref="OfflineSyncServiceExtensions.AddFieldServiceOfflineSync"/> — the same
    /// REST-vs-local DI split <see cref="AddServiceOrderWorkflow"/> already uses.
    /// </summary>
    private static void AddOfflineSync(MauiAppBuilder builder)
    {
        builder.Services.AddSingleton<ILocalServiceOrderStore, SqliteLocalServiceOrderStore>();
        builder.Services.AddSingleton<ILocalActionOutbox, SqliteLocalActionOutbox>();
        builder.Services.AddSingleton<ILocalSyncCursorStore, SqliteLocalSyncCursorStore>();
        builder.Services.AddSingleton<ILocalMediaStagingStore, SqliteLocalMediaStagingStore>();
        // XD01-438: one SQLCipher tile table — the z/x/y basemap cache and the ITileCache offline map packs read through.
        builder.Services.AddSingleton(sp => new SqliteLocalVectorTileCache(
            LocalOfflineDatabase.GetConnectionAsync, sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton<ILocalVectorTileCache>(sp => sp.GetRequiredService<SqliteLocalVectorTileCache>());
        builder.Services.AddSingleton<ITileCache>(sp => sp.GetRequiredService<SqliteLocalVectorTileCache>());
        // XD01-464: deleting an offline map pack (Offline maps panel) evicts its cached tiles from that table.
        builder.Services.AddSingleton<ITileLayerVersionEviction>(sp => sp.GetRequiredService<SqliteLocalVectorTileCache>());
        // XD01-276: offline cache backing NearestAvailableCtoAssigner (XD01-273) with zero connectivity.
        builder.Services.AddSingleton<ILocalCtoPortCacheStore, SqliteLocalCtoPortCacheStore>();

        var fieldServiceServerBaseUrl = builder.Configuration["FieldServiceServer:BaseUrl"]
            ?? throw new InvalidOperationException("FieldServiceServer:BaseUrl is not configured.");
        builder.Services.AddFieldServiceOfflineSync(fieldServiceServerBaseUrl.TrimEnd('/') + "/api/field-service/sync");

        // Guarded field-work transitions (XD01-295) — same base host, different endpoint.
        builder.Services.AddFieldWorkTransitionClient(fieldServiceServerBaseUrl.TrimEnd('/') + "/api/field-service/orders");

        // XD01-651: field-work transitions are recorded on the device and queued as actions, which sync replays through
        // the guarded route above (MauiSyncGateway picks the replayer up).
        builder.Services.AddSingleton<ILocalFieldWorkActionQueue, SqliteLocalFieldWorkActionQueue>();
        builder.Services.AddScoped<FieldWorkActionRecorder>();
        builder.Services.AddScoped<FieldWorkActionReplayer>();

        // XD01-652: field-work photos are kept on the device (app data + the staging table) and uploaded by sync before the
        // actions are replayed; each open order's evidence key is fetched while online so its photos can be signed offline.
        builder.Services.AddFieldWorkPhotoClient(fieldServiceServerBaseUrl.TrimEnd('/') + "/api/field-service/orders");
        builder.Services.AddSingleton<IFieldWorkPhotoFiles, MauiFieldWorkPhotoFiles>();
        builder.Services.AddSingleton<ILocalEvidenceKeyStore, SqliteLocalEvidenceKeyStore>();
        builder.Services.AddScoped<FieldWorkEvidenceKeyCache>();
        // XD01-674: each open order's US catalog item codes, fetched by sync so the BoQ picker works offline.
        builder.Services.AddFieldWorkItemCodeClient(fieldServiceServerBaseUrl.TrimEnd('/') + "/api/field-service/orders");
        builder.Services.AddSingleton<ILocalFieldWorkItemCodeStore, SqliteLocalFieldWorkItemCodeStore>();
        builder.Services.AddScoped<FieldWorkItemCodeCache>();
        builder.Services.AddScoped<FieldWorkPhotoStager>();
        builder.Services.AddScoped<FieldWorkPhotoUploader>();

        // XD01-653: the FTTH drop-install checklist on a real order — its steps queued as actions (replayed through the FTTH
        // route, never the field-work one) and its evidence photos kept as slot photos.
        builder.Services.AddFtthDropInstallTransitionClient(fieldServiceServerBaseUrl.TrimEnd('/') + "/api/field-service/isp/ftth-drop-install");
        builder.Services.AddScoped<FtthChecklistRecorder>();

        // XD01-276: connectivity-aware outbox flush on reconnect, started once from App's constructor.
        builder.Services.AddSingleton<ConnectivitySyncTrigger>();
    }

    /// <summary>
    /// Field-work photo evidence capture (XD01-244): the portable gate/sign/verify pipeline
    /// (<see cref="EvidenceCaptureService"/>, <c>GeoAssets.Shared</c>) layered under the
    /// SkiaSharp watermark composer and GPS/compass/camera orchestration, both MAUI-only.
    ///
    /// The signing key is per order (XD01-652): the server derives it from its own signing key, and the device fetches each
    /// open field-work order's while online (<see cref="FieldWorkEvidenceKeyCache"/>, refreshed by sync) and passes it to
    /// <see cref="MauiEvidenceCaptureGateway.CaptureAsync"/> — never a key committed to source or generated on the device.
    /// The captured photo is then kept for upload by <see cref="FieldWorkPhotoStager"/>.
    /// </summary>
    private static void AddEvidenceCapture(MauiAppBuilder builder)
    {
        builder.Services.AddFieldWorkEvidenceCapture();
        builder.Services.AddSingleton<IEvidenceWatermarkComposer, SkiaEvidenceWatermarkComposer>();
        builder.Services.AddSingleton<ITrustedTimestampProvider, SntpTrustedTimestampProvider>();
        builder.Services.AddScoped<MauiEvidenceCaptureGateway>();
    }

    /// <summary>
    /// Pole census mobile workflow (XD01-260) — registers <see cref="MauiPoleCensusGateway"/> and its pole lookup, which
    /// falls back to the map's copy of the pole offline (<see cref="PoleCensusPoleLookup"/>, XD01-668).
    /// </summary>
    private static void AddPoleCensus(MauiAppBuilder builder)
    {
        builder.Services.AddScoped<PoleCensusPoleLookup>();
        builder.Services.AddScoped<MauiPoleCensusGateway>();
    }
}
