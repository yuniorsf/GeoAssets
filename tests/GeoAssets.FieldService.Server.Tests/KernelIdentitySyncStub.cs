using System.Text.Json;
using GeoAssets.Identity.Authorization.Models;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>
/// XD01-560's test rig: the kernel's two identity sync feeds stubbed with WireMock.Net — answered only to the
/// <see cref="ServiceCallerToken"/>'s bearer, 401 to anything else, as the kernel does — and the real FieldService
/// <c>Program</c> booted against it with a <see cref="MutableServiceCallerToken"/> standing in for ServiceAuth's MSAL provider.
/// </summary>
internal sealed class KernelIdentitySyncStub : IDisposable
{
    public const string ServiceCallerToken = "service-caller-token-560";
    public const string GrantsPath = "/api/identity/organization-grants/sync";
    public const string ScopedRolesPath = "/api/identity/scoped-role-assignments/sync";

    public static readonly OrganizationGrantSyncEntry Grant = new()
    {
        SequenceNumber = 1,
        GrantId = Guid.Parse("67a70000-0000-4000-8000-000000000560"),
        GranteeOrganizationId = Guid.Parse("b1b0b1b0-0000-4000-8000-000000000560"),
        ResourceOrganizationId = Guid.Parse("c0e1ba00-0000-4000-8000-000000000560"),
        IsActive = true,
        AllowedActions = ["read"],
    };

    public static readonly ScopedRoleAssignmentSyncEntry ScopedRole = new()
    {
        SequenceNumber = 1,
        UserId = Guid.Parse("7ec70000-0000-4000-8000-000000000560"),
        ExternalObjectId = "oid-technician-560",
        ResourceOrganizationId = Guid.Parse("c0e1ba00-0000-4000-8000-000000000560"),
        RoleNames = ["Contractor C1"],
        PermissionCodes = ["service-orders:read"],
        IsActive = true,
    };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public KernelIdentitySyncStub()
    {
        Server = WireMockServer.Start();
        Answer(GrantsPath, Grant);
        Answer(ScopedRolesPath, ScopedRole);
        Server.Given(Request.Create().UsingAnyMethod()).AtPriority(100)
            .RespondWith(Response.Create().WithStatusCode(401).WithHeader("WWW-Authenticate", "Bearer"));
    }

    public WireMockServer Server { get; }

    /// <summary>What <c>OrganizationGrantSync:CoreApiBaseUrl</c> names: the stub's <c>/api/identity</c>.</summary>
    public string IdentityBaseUrl => Server.Urls[0] + "/api/identity";

    /// <summary>The <c>Authorization</c> header of every request to <paramref name="path"/> (null when it had none).</summary>
    public IReadOnlyList<string?> AuthorizationsTo(string path) =>
        [.. Server.LogEntries
            .Where(e => string.Equals(e.RequestMessage?.Path, path, StringComparison.Ordinal))
            .Select(e => e.RequestMessage?.Headers is { } headers
                && headers.FirstOrDefault(h => string.Equals(h.Key, "Authorization", StringComparison.OrdinalIgnoreCase)) is { Value: { } values }
                    ? values.FirstOrDefault()
                    : null)];

    /// <summary>From now on, every request is answered <paramref name="statusCode"/>, whatever its token.</summary>
    public void FailEverything(int statusCode)
    {
        Server.Reset();
        Server.Given(Request.Create().UsingAnyMethod()).RespondWith(Response.Create().WithStatusCode(statusCode));
    }

    public void Dispose()
    {
        Server.Stop();
        Server.Dispose();
    }

    private void Answer<T>(string path, T entry) =>
        Server.Given(Request.Create().WithPath(path).UsingGet().WithHeader("Authorization", "Bearer " + ServiceCallerToken))
            .AtPriority(1)
            .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "application/json")
                .WithBody(JsonSerializer.Serialize(new[] { entry }, Json)));
}
