using GeoAssets.Shared.Services.FeatureActions;
using Blazored.LocalStorage;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Navigation;
using GeoAssets.Core.Providers;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Authentication;
using GeoAssets.IpBilling.UI.Navigation;
using GeoAssets.NeutralOperator.Rest;
using GeoAssets.NeutralOperator.UI;
using GeoAssets.NeutralOperator.UI.Navigation;
using GeoAssets.Projects.Rest;
using GeoAssets.Shared.Interfaces;
using GeoAssets.Shared.Localization;
using GeoAssets.Shared.Navigation;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Services.FieldWork;
using GeoAssets.Shared.Services.OrderDetail;
using GeoAssets.Shared.Services.Observability;
using GeoAssets.Shared.Services.ReferenceLayers;
using GeoAssets.Shared.Services.Rendering;
using GeoAssets.Shared.Theming;
using GeoAssets.Web;
using GeoAssets.Web.Extensions;
using GeoAssets.Web.Services;
using GeoAssets.Web.Services.Identity;
using GeoAssets.Web.Services.Map;
using GeoAssets.Web.Services.Session;
using GeoAssets.Workflow;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Rest;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.JSInterop;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// Per-developer, git-ignored overrides (e.g. real AzureAdCiam tenant/client IDs, kept out of
// the public repo — see wwwroot/appsettings.Local.json.example). Silently absent for anyone
// who hasn't created the file; loaded last so it wins over appsettings.{Environment}.json.
if (builder.HostEnvironment.IsDevelopment())
{
    using var localSettingsHttp = new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) };
    try
    {
        // GetStreamAsync returns a stream backed by the browser's fetch API, which only
        // supports async reads — AddJsonStream parses synchronously (JsonDocument.Parse),
        // which throws "net_http_synchronous_reads_not_supported" the moment the file is
        // actually present. Materialize the content as a string first (fully async), then
        // hand AddJsonStream a plain in-memory stream, which supports synchronous reads.
        var localSettingsJson = await localSettingsHttp.GetStringAsync(new Uri("appsettings.Local.json", UriKind.Relative));
        builder.Configuration.AddJsonStream(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(localSettingsJson)));
    }
    catch (HttpRequestException)
    {
        // appsettings.Local.json not present — fine, it's optional.
    }
}

// ── Authentication (XD01-48: provider-agnostic seam; defaults to Entra External ID (CIAM)
// tenant via MSAL — see EntraCiamWasmAuthenticationProvider) ─────────────────────────────────
builder.Services.AddGeoAssetsWasmAuthentication(builder.Configuration);

// ── Authorization ─────────────────────────────────────────────────────────────
builder.Services.AddAuthorizationCore();

// ICurrentUserAccessor reads the current user from Blazor's MSAL auth state — needed by
// both identity backends below (InMemory dev seeding and Rest), so registered once here.
builder.Services.AddScoped<ICurrentUserAccessor, BlazorWasmCurrentUserAccessor>();

// ── Session timeout (inactivity = configurable via appsettings.json → Session) ─
builder.Services.Configure<SessionConfig>(opts =>
    builder.Configuration.GetSection("Session").Bind(opts));
builder.Services.AddScoped<SessionTimeoutService>();

// ── Auth navigation (Blazor remote-auth login/logout wrappers — vendor-agnostic per
// BlazorRemoteAuthNavigationService's doc comment, XD01-50) ──────────────────────────────────
builder.Services.AddScoped<IAuthNavigationService, BlazorRemoteAuthNavigationService>();

// ── Infrastructure ────────────────────────────────────────────────────────────
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped(sp => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddBlazoredLocalStorage();

// ── Localization ──────────────────────────────────────────────────────────────
builder.Services.AddGeoAssetsLocalization(opts =>
{
    opts.DefaultCulture = "es";
    opts.SupportedCultures = ["es", "en", "pt"];
});

// ── Theming (dark/light/system, XD01-76) ────────────────────────────────────────
builder.Services.AddGeoAssetsTheming();
builder.Services.AddScoped<AppInsightsService>();
builder.Services.AddScoped<IAnalyticsService>(sp => sp.GetRequiredService<AppInsightsService>());

// ── GeoAssets core services ───────────────────────────────────────────────────

// Asset provider — REST API client, wrapped by the observable decorator.
// TODO: add a "loading" state to the UI while the provider initializes and remove the "Loading..." placeholder from the map.
// TODO: load by configuration and support multiple provider types (e.g. in-memory for dev, REST for prod).
// Provider pool — still needed by Rest/WFS/WMS/Shapefile plugins even though the "Local
// Collection" (InMemory) plugin option itself is gone (XD01-131).
builder.Services.AddSingleton<IProviderPool, ProviderPool>();

// GeoAssets.Server base URL — required by every Rest-backed domain (Assets' RestProviderPlugin,
// ServiceOrders' RestServiceOrderRepository, Identity's Rest repositories) and by the
// AuthorizationMessageHandler below. No InMemory/dev fallback remains after XD01-129/XD01-130/
// XD01-131 removed every non-Rest option, so a missing value must fail fast here — rather than
// silently authorizing requests against an empty-string URL, which used to leave every call to
// GeoAssets.Server unauthenticated instead of visibly broken (XD01-132).
var geoAssetsServerBaseUrl = builder.Configuration["GeoAssetsServer:BaseUrl"]
    ?? throw new InvalidOperationException("GeoAssetsServer:BaseUrl is not configured.");

// The "GeoAssetsServer" named HttpClient that RestProviderFactory requests (XD01-17) attaches the CIAM access token,
// scoped to the configured, trusted gateway origin only — GeoAssetsServer:ApiScope's, or a GeoAssetsServer:RouteScopes
// entry's for a request under that route (XD01-397); see GeoAssetsServerClientExtensions.
builder.Services.AddGeoAssetsServerClient(builder.Configuration, geoAssetsServerBaseUrl);

// The token the map fetches WMS tiles from the gateway with (XD01-96), from the same MSAL token provider and scope routes
// as the "GeoAssetsServer" client; a WMS server elsewhere gets none. Replaces AddGeoAssetsPanelState's fallback.
builder.Services.AddScoped<IMapTileAccessProvider, MsalMapTileAccessProvider>();

// The map context menu's feature actions (XD01-370): GET /api/geoassets/features/{id}/actions on GeoAssets.Server,
// through the token-carrying "GeoAssetsServer" client above.
builder.Services.AddFeatureActionsRest(geoAssetsServerBaseUrl);

// Another organization's assets as a map reference layer (XD01-331): GET /api/geoassets/organizations/{id}/reference-features
// on GeoAssets.Server, through the same token-carrying "GeoAssetsServer" client.
builder.Services.AddReferenceFeaturesRest(geoAssetsServerBaseUrl);

// GeoAssets.IpBilling.Server base URL (XD01-178) — a separate host/origin from GeoAssets.Server (XD01-177), so it gets
// its own AuthorizationMessageHandler scoped to its own URL: GeoAssetsIpBillingServer:ApiScope's token, or the kernel's
// while that is blank (XD01-343); see IpBillingServerClientExtensions.
var geoAssetsIpBillingServerBaseUrl = builder.Configuration["GeoAssetsIpBillingServer:BaseUrl"]
    ?? throw new InvalidOperationException("GeoAssetsIpBillingServer:BaseUrl is not configured.");

builder.Services.AddGeoAssetsIpBillingServerClient(builder.Configuration, geoAssetsIpBillingServerBaseUrl);

// ── GeoAssets Identity — HTTP-backed against GeoAssets.Server (XD01-18). InMemory removed
// as an option (XD01-130) — Rest is the only supported backend.
builder.Services.AddGeoIdentityRest();

// IpBilling reference-data admin UI (XD01-178) — Municípios/Lamp Reference pages, backed by
// GeoAssets.IpBilling.Server.
builder.Services.AddIpBillingRest();

// Tenant ISP self-service portal (XD01-269) — backed by GeoAssets.Server's
// /api/isp/tenant-portal/* endpoints.
builder.Services.AddIspTenantPortalRest();

// Pending-invitation redirect check (XD01-89) — registered here (not inside AddGeoIdentityRest)
// since its dependencies (ICurrentUserAccessor, IPendingInvitationRepository, NavigationManager)
// are already registered above.
builder.Services.AddScoped<InvitationRedirectGate>();

// Provider plugins (XD01-428, ADR-002 D2) — the bundled REST/WFS/WMS/Shapefile modules, discovered for the browser host,
// with the plugin registry the UI reads and the Shapefile export/import tools.
builder.Services.AddWebProviderPlugins(builder.Configuration);

// Boot loader — orchestrates the first-run provider selection flow.
builder.Services.AddScoped<IBootLoader, BootLoaderService>();

// Cross-cutting panel state (XD01-82/83) — lets AssetTypeManager/ProviderPoolPanel/AssetList/
// Index self-inject their map-context and selection state instead of receiving them as
// parameters/EventCallbacks from whatever page hosts them (XD01-84). ProviderConnectionMapRenderer
// is force-resolved once in Index.razor's OnInitializedAsync to start its IProviderPool.EntryAdded
// subscription — merely registering it here isn't enough to make it run.
builder.Services.AddGeoAssetsPanelState();
builder.Services.AddScoped<ProviderConnectionMapRenderer>();
// The map layer renderer strategy chain (XD01-422) the map, the pool panel and the renderer above draw through.
builder.Services.AddProviderMapLayerRenderers();

// Left-nav menu (XD01-79/85) — discovers every concrete MenuItemBase in the assembly holding
// OverviewMenuItem/LayersMenuItem/etc., and in the vertical UI libraries (XD01-378), and assembles
// them into the MenuRegistry NavMenu.razor builds its tree from.
builder.Services.AddGeoAssetsNavigation(
    typeof(OverviewMenuItem).Assembly,
    typeof(IspTenantPortalMenuItem).Assembly,
    typeof(AdminIpBillingMunicipiosMenuItem).Assembly);

// Proxy follows the active pool entry; wrapped by the attribute-schema-validating
// decorator (XD01-10), then the observable decorator.
builder.Services.AddSingleton<ActiveAssetProvider>();
builder.Services.AddSingleton<IAssetProvider>(sp => new ObservableAssetProvider(
    new ValidatingAssetProvider(sp.GetRequiredService<ActiveAssetProvider>()),
    sp.GetRequiredService<ILogger<ObservableAssetProvider>>(),
    sp.GetRequiredService<TimeProvider>()));
builder.Services.AddSingleton<FeatureRenderPipeline>();

builder.Services.AddScoped<IStorageService, WebStorageService>();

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
// The kernel's tile layers (XD01-436) HybridLodMapLayerRenderer draws the kernel's provider entry from — in MapLibre mode,
// and in the Leaflet modes with MapInterop:LeafletTileSplit.
builder.Services.AddScoped<IMapTileLayerInterop>(sp => sp.GetRequiredService<MapInteropService>());

builder.Services.AddScoped<AssetService>();
builder.Services.AddScoped<IAssetService>(sp => new ObservableAssetService(
    sp.GetRequiredService<AssetService>(),
    sp.GetRequiredService<ILogger<ObservableAssetService>>(),
    sp.GetRequiredService<TimeProvider>()));

// ── Service Order workflow — REST-backed via GeoAssets.Server (XD01-8). OrderTypes are also
// loaded from the server below, overlaying the seeded defaults — see AddWorkflowRest's doc
// comment. InMemory removed as an option (XD01-129) — Rest is the only supported backend.
// XD01-378: the server's order-types route lists the types it registers in code (shared pole use
// among them) with the persisted ones, so the client registers no vertical's types of its own.
builder.Services.AddOrderTypeRegistry();
builder.Services.AddSingleton<OrderTypeCatalogLoader>();
// XD01-568: whether those types loaded — the service-order UI's notice and on-demand reload (OrderTypeCatalogNotice).
builder.Services.AddSingleton<IOrderTypeCatalogState>(sp => sp.GetRequiredService<OrderTypeCatalogLoader>());

// XD01-384: through the gateway (GeoAssetsServer:BaseUrl / ServiceOrders:ApiBaseUrl are the gateway's): the kernel's
// /api/workflow, and each order type the kernel's registry names a vertical route for at that route on the same origin
// (/api/v/neutral-operator/workflow/... for the NeutralOperator vertical) — no vertical host name in the client.
var serviceOrdersApiBaseUrl = builder.Configuration["ServiceOrders:ApiBaseUrl"]
    ?? throw new InvalidOperationException("ServiceOrders:ApiBaseUrl is not configured.");
builder.Services.AddDescriptorRoutedWorkflowRest(serviceOrdersApiBaseUrl);
// XD01-650: the dispatcher's field-work orders and their dispatch to a contractor's technician — FieldService's routes
// through the gateway (/api/field-service/**), with the signed-in user's token; FieldService publishes no order-type
// descriptors, so the routed list above never shows these orders.
builder.Services.AddFieldWorkDispatchClient(geoAssetsServerBaseUrl.TrimEnd('/') + "/api/field-service");
// XD01-388: the NeutralOperator vertical's ports (staged occupancy, shared-use dispatch) and problem codes over that routing.
builder.Services.AddDescriptorRoutedNeutralOperatorRest();

// Map box/fence selection (XD01-310) resolves through the server's selection/resolve route —
// replaces the "not available" fallback AddGeoAssetsPanelState registers. Scoped (XD01-513): it resolves against the
// kernel and every silo the pool shows, under the open Project's layer scope (LayerScopeWorkspace is scoped).
builder.Services.AddScoped<IMapSelectionResolver>(sp => new RestMapSelectionResolver(
    sp.GetRequiredService<RestMapSelectionClient>(),
    sp.GetRequiredService<IProviderPool>(),
    sp.GetRequiredService<GeoAssets.Shared.Services.LayerLegend.LayerScopeWorkspace>()));

builder.Services.AddServiceOrderRules();
builder.Services.AddScoped<WorkflowPrincipalFactory>();

// The order detail's vertical panels and dispatch dialogs (XD01-378) — the NeutralOperator
// vertical's occupancy panel and shared-use dispatch dialog.
builder.Services.AddOrderDetailPanels();
builder.Services.AddNeutralOperatorUi();

// SLA breach reporting (XD01-233) — no regulatory SlaGuardEngine matrix is configured yet
// (see SlaMatrixRow's doc comment on why one is never hardcoded here), so this registers in
// its documented "not configured" state until a host supplies the real REN 1.000/Sabesp ISAP
// durations.
builder.Services.AddSlaBreachReporting();

// ── Project session (XD01-142) — REST-backed against GeoAssets.Server, same pattern as
// the Service Order workflow above. IProjectSessionService owns the currently-open Project's
// load/reconnect/dirty/save-discard/close-guard lifecycle; nothing calls OpenAsync yet (that's
// XD01-145/146's job), this makes the service resolvable once they do.
var projectsApiBaseUrl = builder.Configuration["Projects:ApiBaseUrl"]
    ?? throw new InvalidOperationException("Projects:ApiBaseUrl is not configured.");
builder.Services.AddProjectsRest(projectsApiBaseUrl);
builder.Services.AddScoped<IProjectSessionService, BlazorProjectSessionService>();

// Project autosave (XD01-143) — silent background safety net on top of IProjectSessionService,
// separate from the explicit close/logout guard. InitAsync (called from App.razor.cs) loads
// the persisted on/off + interval preference and starts the tick loop.
builder.Services.AddScoped<IProjectAutosaveService, ProjectAutosaveService>();

// ── Build + seed + run ────────────────────────────────────────────────────────
var host = builder.Build();

var logger = host.Services.GetRequiredService<ILogger<Program>>();
logger.LogInformation("GeoAssets starting — environment: {Environment}", builder.HostEnvironment.Environment);

// The server's order types over the built-in defaults, before the first render. A session that starts from the sign-in
// redirect has no token yet: the loader then keeps the defaults and App loads them once the user is signed in (XD01-516).
// A failed load (a vertical's host down, its 401 or 5xx) or a slow one never stops the client: it starts with the defaults
// and the loader retries in the background and when the service-order UI opens (XD01-568).
await host.Services.GetRequiredService<OrderTypeCatalogLoader>().LoadAtStartupAsync();

// Application Insights (XD01-53) — initialized from configuration instead of the connection
// string being hardcoded in wwwroot/index.html, which (unlike appsettings.json) is served
// verbatim with zero fetch/parse step, so a hardcoded value there is committed and live the
// moment anyone opens the page source. Off until Observability:ExportEnabled is true (XD01-440's
// switch, the same one the hosts' OTLP export obeys) and a connection string is supplied (the
// gitignored appsettings.Local.json in development, GEOASSETS_APPINSIGHTS_CONNECTION_STRING in the image).
var appInsightsConnectionString = AppInsightsActivation.ConnectionStringToInitialize(builder.Configuration);
if (appInsightsConnectionString is not null)
{
    // A malformed connection string makes the SDK throw ("Please provide instrumentation key");
    // telemetry must never keep the app from starting.
    try
    {
        await host.Services.GetRequiredService<IJSRuntime>()
            .InvokeVoidAsync("appInsightsInterop.init", appInsightsConnectionString);
    }
    catch (JSException ex)
    {
        logger.LogWarning(ex, "Application Insights could not be initialized; continuing without browser telemetry.");
    }
}

await host.RunAsync();
