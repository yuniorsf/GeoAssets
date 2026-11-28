using Yarp.ReverseProxy.Configuration;

namespace GeoAssets.Gateway;

/// <summary>
/// Builds the gateway's route/cluster table (XD01-213, per-tenant silo selection XD01-289, the vertical routes and the
/// kernel catch-all XD01-384): for each proxied path, one dedicated-silo route per provisioned tenant domain
/// (<see cref="TenantDomainHeader"/> matched against that domain's exact value, case-insensitively, each at a lower
/// <c>Order</c> than the shared route — lower runs first in YARP's precedence) and a shared multi-tenant route matching
/// the identical path pattern with no header condition, so a silo tenant's request is routed to its own cluster even
/// though all routes match the same path, while a request carrying no domain, or a domain with no provisioned silo, falls
/// through to the shared cluster rather than an arbitrary/wrong tenant's silo.
/// <list type="bullet">
///   <item><c>/api/geoassets/**</c>, <c>/api/ip-billing/**</c>, <c>/api/field-service/**</c> — forwarded as they are.</item>
///   <item><see cref="NeutralOperatorPathPrefix"/><c>/**</c> — the NeutralOperator vertical (ADR-001 Phase 7), its prefix
///   rewritten to <c>/api/**</c> (query string kept): <c>/api/v/neutral-operator/workflow/service-orders</c> reaches the
///   destination's <c>/api/workflow/service-orders</c>. The destination is configuration — <c>NeutralOperator.Server</c>
///   in production, the kernel itself while it still hosts the module (the rollback), whose routes are the same.</item>
///   <item>The kernel catch-all — every other <c>/api/**</c>, the OGC <c>/wms</c>/<c>/wfs</c> endpoints and the tile
///   endpoints <c>/tiles/**</c> (XD01-434), at the
///   highest <c>Order</c> (lowest precedence) of the table, so the kernel's APIs answer through the gateway unchanged.</item>
///   <item>A path route per GeoAssets silo (XD01-483): <see cref="SilosPathPrefix"/><c>/{tenantDomain}/tiles/**</c> reaches
///   that silo's <c>/tiles/**</c> (<see cref="SiloTilesPath"/>), the <c>/silos/{tenantDomain}</c> prefix removed and sent as
///   <c>X-Forwarded-Prefix</c> (<see cref="SiloPathPrefix"/>, overwriting what the caller sent), so the silo's
///   <c>style.json</c> writes its tile URLs under the prefix and a silo's tiles never share a URL with another silo's or the
///   kernel's. One route per configured domain, matched on the path alone; any other <c>/silos/**</c> path — an unknown
///   domain, or a known one's non-tile path — is the gateway's own 404 (<see cref="MapUnknownSiloPaths"/>) and never
///   reaches a backend.</item>
/// </list>
/// Every route forwards the caller's <c>Authorization</c> header untouched (the gateway authorizes nothing; each backend
/// validates the token and decides), sets <c>X-Forwarded-For/Proto/Host/Prefix</c> (overwriting what the caller sent: a
/// caller's <c>X-Forwarded-Prefix</c> is dropped, since the gateway serves at no path base, except on the silo path routes,
/// which set their own),
/// drops every <see cref="UntrustedOrganizationHeaders"/> header (a backend never takes the organization from a header;
/// dropping it here is defence in depth) and drops the backends' own CORS response headers (<see cref="BackendCorsResponseHeaders"/>):
/// the gateway is the one CORS authority the browser talks to, so a backend's duplicate can never produce a second
/// <c>Access-Control-Allow-Origin</c>.
/// </summary>
internal static class GatewayRouteCatalog
{
    public const string TenantDomainHeader = "X-Tenant-Domain";

    /// <summary>The NeutralOperator vertical's public prefix (ADR-001: <c>/api/v/{vertical}/…</c>).</summary>
    public const string NeutralOperatorPathPrefix = "/api/v/neutral-operator";

    /// <summary>
    /// The <c>Order</c> the kernel catch-all's routes start at: above every other route of the table (theirs count from 1,
    /// one per provisioned silo plus the shared route), so the catch-all only answers what no other route matches.
    /// </summary>
    public const int KernelCatchAllFirstOrder = 10_000;

    /// <summary>The kernel's OGC WMS endpoint — the map-tile traffic the <c>tiles</c> rate-limit policy covers (XD01-393); its requests carry a bearer token since XD01-96.</summary>
    public const string WmsPath = "/wms";

    /// <summary>The kernel's OGC WFS endpoint — rate-limited with <see cref="WmsPath"/> by the <c>tiles</c> policy (XD01-393).</summary>
    public const string WfsPath = "/wfs";

    /// <summary>
    /// The kernel's MapLibre tile endpoints (XD01-434): <c>/tiles/style.json</c> and <c>/tiles/{set}/{v}/{z}/{x}/{y}.mvt|.png</c>,
    /// forwarded as they are — bearer token included — and rate-limited by the <c>tiles</c> policy with <see cref="WmsPath"/>.
    /// </summary>
    public const string TilesPathPrefix = "/tiles";

    /// <summary>The public prefix of the per-silo path routes (XD01-483): <c>/silos/{tenantDomain}/tiles/**</c>.</summary>
    public const string SilosPathPrefix = "/silos";

    /// <summary>The header the silo path routes send their prefix in; every other route drops a caller's.</summary>
    public const string ForwardedPrefixHeader = "X-Forwarded-Prefix";

    /// <summary>
    /// The <c>Order</c> of the gateway's own 404 for <see cref="SilosPathPrefix"/><c>/**</c>: above every route of the table,
    /// so a configured silo's path route always answers first.
    /// </summary>
    public const int UnknownSiloPathOrder = int.MaxValue;

    /// <summary>Organization headers no caller may hand a backend: dropped from every proxied request.</summary>
    public static readonly IReadOnlyList<string> UntrustedOrganizationHeaders = ["X-GeoAssets-Organization-Id", "X-Organization-Id"];

    /// <summary>The CORS response headers dropped from every backend response; the gateway's own CORS policy sets them.</summary>
    public static readonly IReadOnlyList<string> BackendCorsResponseHeaders =
    [
        "Access-Control-Allow-Origin",
        "Access-Control-Allow-Credentials",
        "Access-Control-Allow-Headers",
        "Access-Control-Allow-Methods",
        "Access-Control-Expose-Headers",
        "Access-Control-Max-Age",
    ];

    private const string CatchAll = "{**catch-all}";

    /// <summary>
    /// The shared-cluster address and the dedicated-silo addresses for one proxied service,
    /// keyed by the tenant domain each silo is provisioned for. Empty
    /// <paramref name="SiloAddressesByTenantDomain"/> is valid — every request then falls
    /// through to <paramref name="SharedAddress"/>.
    /// </summary>
    internal sealed record ServiceDestinations(string SharedAddress, IReadOnlyDictionary<string, string> SiloAddressesByTenantDomain);

    public static (IReadOnlyList<RouteConfig> Routes, IReadOnlyList<ClusterConfig> Clusters) Build(
        ServiceDestinations geoAssets, ServiceDestinations ipBilling, ServiceDestinations fieldService, ServiceDestinations neutralOperator)
    {
        ArgumentNullException.ThrowIfNull(geoAssets);
        ArgumentNullException.ThrowIfNull(ipBilling);
        ArgumentNullException.ThrowIfNull(fieldService);
        ArgumentNullException.ThrowIfNull(neutralOperator);

        var routes = new List<RouteConfig>();
        var clusters = new List<ClusterConfig>();

        AddClusters(clusters, "geoassets", geoAssets);
        AddClusters(clusters, "ip-billing", ipBilling);
        AddClusters(clusters, "field-service", fieldService);
        AddClusters(clusters, "neutral-operator", neutralOperator);

        AddRoutes(routes, "geoassets", "geoassets", $"/api/geoassets/{CatchAll}", geoAssets, firstOrder: 1, pathPattern: null);
        AddRoutes(routes, "ip-billing", "ip-billing", $"/api/ip-billing/{CatchAll}", ipBilling, firstOrder: 1, pathPattern: null);
        AddRoutes(routes, "field-service", "field-service", $"/api/field-service/{CatchAll}", fieldService, firstOrder: 1, pathPattern: null);
        AddRoutes(
            routes, "neutral-operator", "neutral-operator", $"{NeutralOperatorPathPrefix}/{CatchAll}", neutralOperator,
            firstOrder: 1, pathPattern: $"/api/{CatchAll}");

        AddRoutes(routes, "kernel-api", "geoassets", $"/api/{CatchAll}", geoAssets, KernelCatchAllFirstOrder, pathPattern: null);
        AddRoutes(routes, "kernel-wms", "geoassets", WmsPath, geoAssets, KernelCatchAllFirstOrder, pathPattern: null);
        AddRoutes(routes, "kernel-wfs", "geoassets", WfsPath, geoAssets, KernelCatchAllFirstOrder, pathPattern: null);
        AddRoutes(routes, "kernel-tiles", "geoassets", $"{TilesPathPrefix}/{CatchAll}", geoAssets, KernelCatchAllFirstOrder, pathPattern: null);
        AddSiloTilesPathRoutes(routes, geoAssets);

        return (routes, clusters);
    }

    /// <summary>The prefix a silo's path routes carry and forward: <c>/silos/{tenantDomain}</c>, the domain as configured.</summary>
    /// <exception cref="InvalidOperationException"><paramref name="tenantDomain"/> is not a DNS host name.</exception>
    public static string SiloPathPrefix(string tenantDomain)
    {
        ArgumentNullException.ThrowIfNull(tenantDomain);
        if (Uri.CheckHostName(tenantDomain) != UriHostNameType.Dns)
            throw new InvalidOperationException($"The silo tenant domain '{tenantDomain}' is not a DNS host name, so it can't name a {SilosPathPrefix}/{{tenantDomain}} path.");

        return $"{SilosPathPrefix}/{tenantDomain}";
    }

    /// <summary>The public tile path of the silo provisioned for <paramref name="tenantDomain"/>: <c>/silos/{tenantDomain}/tiles/**</c>.</summary>
    public static string SiloTilesPath(string tenantDomain) => $"{SiloPathPrefix(tenantDomain)}{TilesPathPrefix}/{CatchAll}";

    /// <summary>Answers every <see cref="SilosPathPrefix"/><c>/**</c> request no silo path route takes with 404, at the gateway.</summary>
    public static IEndpointConventionBuilder MapUnknownSiloPaths(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        return endpoints.Map($"{SilosPathPrefix}/{CatchAll}", context =>
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            })
            .WithOrder(UnknownSiloPathOrder)
            .WithDisplayName("unknown-silo-path");
    }

    /// <summary>One path route per kernel silo, to its <c>/tiles/**</c>, its prefix removed and forwarded (XD01-483).</summary>
    private static void AddSiloTilesPathRoutes(List<RouteConfig> routes, ServiceDestinations geoAssets)
    {
        foreach (var tenantDomain in geoAssets.SiloAddressesByTenantDomain.Keys)
        {
            var prefix = SiloPathPrefix(tenantDomain);
            var transforms = new List<IReadOnlyDictionary<string, string>> { Transform(("PathRemovePrefix", prefix)) };
            transforms.AddRange(Transforms(pathPattern: null));
            transforms.Add(Transform(("RequestHeader", ForwardedPrefixHeader), ("Set", prefix)));

            routes.Add(new RouteConfig
            {
                RouteId = $"silo-tiles-path-route-{Slugify(tenantDomain)}",
                Order = 1,
                ClusterId = SiloClusterId("geoassets", tenantDomain),
                Match = new RouteMatch { Path = SiloTilesPath(tenantDomain) },
                Transforms = transforms,
            });
        }
    }

    private static void AddClusters(List<ClusterConfig> clusters, string serviceName, ServiceDestinations destinations)
    {
        clusters.Add(SingleDestinationCluster(SharedClusterId(serviceName), destinations.SharedAddress));
        foreach (var (tenantDomain, siloAddress) in destinations.SiloAddressesByTenantDomain)
        {
            clusters.Add(SingleDestinationCluster(SiloClusterId(serviceName, tenantDomain), siloAddress));
        }
    }

    private static void AddRoutes(
        List<RouteConfig> routes,
        string routeName,
        string serviceName,
        string path,
        ServiceDestinations destinations,
        int firstOrder,
        string? pathPattern)
    {
        var transforms = Transforms(pathPattern);

        var order = firstOrder;
        foreach (var tenantDomain in destinations.SiloAddressesByTenantDomain.Keys)
        {
            routes.Add(new RouteConfig
            {
                RouteId = $"{routeName}-silo-route-{Slugify(tenantDomain)}",
                Order = order++,
                ClusterId = SiloClusterId(serviceName, tenantDomain),
                Match = new RouteMatch
                {
                    Path = path,
                    Headers = [new RouteHeader
                    {
                        Name = TenantDomainHeader,
                        Mode = HeaderMatchMode.ExactHeader,
                        Values = [tenantDomain],
                        IsCaseSensitive = false,
                    }],
                },
                Transforms = transforms,
            });
        }

        routes.Add(new RouteConfig
        {
            RouteId = $"{routeName}-shared-route",
            Order = order,
            ClusterId = SharedClusterId(serviceName),
            Match = new RouteMatch { Path = path },
            Transforms = transforms,
        });
    }

    private static List<IReadOnlyDictionary<string, string>> Transforms(string? pathPattern)
    {
        var transforms = new List<IReadOnlyDictionary<string, string>>();
        if (pathPattern is not null)
            transforms.Add(Transform(("PathPattern", pathPattern)));

        transforms.Add(Transform(("X-Forwarded", "Set")));
        transforms.AddRange(UntrustedOrganizationHeaders.Select(header => Transform(("RequestHeaderRemove", header))));
        transforms.AddRange(BackendCorsResponseHeaders.Select(header => Transform(("ResponseHeaderRemove", header), ("When", "Always"))));
        return transforms;
    }

    private static Dictionary<string, string> Transform(params (string Key, string Value)[] entries) =>
        entries.ToDictionary(e => e.Key, e => e.Value, StringComparer.OrdinalIgnoreCase);

    private static string SharedClusterId(string serviceName) => $"{serviceName}-shared";

    private static string SiloClusterId(string serviceName, string tenantDomain) => $"{serviceName}-silo-{Slugify(tenantDomain)}";

    private static ClusterConfig SingleDestinationCluster(string clusterId, string address) => new()
    {
        ClusterId = clusterId,
        Destinations = new Dictionary<string, DestinationConfig>(StringComparer.Ordinal)
        {
            ["destination1"] = new DestinationConfig { Address = address },
        },
    };

    /// <summary>A tenant domain turned into a valid, readable route/cluster id fragment — dots and anything non-alphanumeric become hyphens.</summary>
    private static string Slugify(string tenantDomain)
    {
        var chars = tenantDomain.ToUpperInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray();
        return new string(chars);
    }
}
