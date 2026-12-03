using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using GeoAssets.Identity.Authorization.Services;

namespace GeoAssets.Observability.Integration.Tests.Hosts;

/// <summary>
/// The kernel as the IP-billing host reaches it, in process: the caller's <c>/api/identity/me</c> (<see cref="ManagerToken"/>
/// may manage the reference data), the bootstrap registration PUTs, and the grant upsert — which fails (503) for a grantee in
/// <see cref="UnavailableFor"/> and creates the grant for any other. Thread-safe.
/// </summary>
internal sealed class IpBillingKernelStub : HttpMessageHandler
{
    public const string ManagerToken = "reference-manager";
    public static readonly Guid ManagerId = new("00000000-0000-4000-8000-000000000530");

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly string[] ManagerPermissions = ["ip-billing:reference-manage", "ip-billing:read"];

    /// <summary>The grantee organizations whose upsert the kernel answers 503.</summary>
    public ConcurrentDictionary<Guid, bool> UnavailableFor { get; } = new();

    /// <summary>The grantee of every upsert received, in order.</summary>
    public ConcurrentQueue<Guid> Upserts { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var path = request.RequestUri!.AbsolutePath;
        var segments = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (request.Method == HttpMethod.Get && string.Equals(path, "/api/identity/me", StringComparison.Ordinal))
            return Me(request);
        if (request.Method == HttpMethod.Put && segments is ["api", "identity", "verticals", _, "permissions"])
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        if (request.Method == HttpMethod.Put && string.Equals(path, "/api/identity/organization-grants", StringComparison.Ordinal))
            return await UpsertAsync(request, cancellationToken);

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Me(HttpRequestMessage request)
    {
        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: ManagerToken })
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);

        return Json(HttpStatusCode.OK, JsonSerializer.Serialize(
            new
            {
                id = ManagerId,
                email = "reference-manager@example.test",
                displayName = ManagerToken,
                organizationId = (Guid?)null,
                roles = Array.Empty<string>(),
                claims = Array.Empty<object>(),
                permissions = ManagerPermissions,
            },
            Web));
    }

    private async Task<HttpResponseMessage> UpsertAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var upsert = JsonSerializer.Deserialize<OrganizationGrantUpsertRequest>(
            await request.Content!.ReadAsStringAsync(cancellationToken), Web)!;
        Upserts.Enqueue(upsert.Key.GranteeOrganizationId);

        if (UnavailableFor.ContainsKey(upsert.Key.GranteeOrganizationId))
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

        var grant = new OrganizationGrantDto(
            Guid.NewGuid(), upsert.Key.GranteeOrganizationId, upsert.Key.ResourceOrganizationId, upsert.Key.ResourceType, upsert.Key.ScopeId,
            upsert.AllowedActions, upsert.RequiredRole, upsert.ExpiresAt, upsert.GrantedBy,
            new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc), IsActive: true);
        return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new OrganizationGrantUpsertResult(grant, OrganizationGrantUpsertOutcome.Created), Web));
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}
