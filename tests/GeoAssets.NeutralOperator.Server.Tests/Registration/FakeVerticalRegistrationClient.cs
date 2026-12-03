using System.Collections.Concurrent;
using GeoAssets.Identity.Authorization.Modules;
using GeoAssets.Workflow.Registry;
using GeoAssets.Workflow.Rest;

namespace GeoAssets.NeutralOperator.Server.Tests.Registration;

/// <summary>The kernel's registration routes as the registration loop calls them: records each call, and fails the ones it is told to.</summary>
internal sealed class FakeVerticalRegistrationClient : IVerticalRegistrationClient
{
    public const string OrderTypes = "order-types";
    public const string Permissions = "permissions";

    private readonly ConcurrentQueue<(string Kind, string VerticalId, object Payload, string? TenantDomain)> _calls = new();

    /// <summary>Decides, per call kind (<see cref="OrderTypes"/> or <see cref="Permissions"/>), whether a kernel call fails.</summary>
    public Func<string, bool> Fails { get; set; } = _ => false;

    /// <summary>Decides, per silo (its tenant domain), whether a call to it fails (XD01-520).</summary>
    public Func<string, bool> SiloFails { get; set; } = _ => false;

    /// <summary>The kernel's calls only — what the registration did before it published to silos.</summary>
    public IReadOnlyList<(string Kind, string VerticalId, object Payload)> Calls =>
        [.. _calls.Where(c => c.TenantDomain is null).Select(c => (c.Kind, c.VerticalId, c.Payload))];

    public IReadOnlyList<string> Kinds => [.. Calls.Select(c => c.Kind)];

    /// <summary>Every call, the silos' included, with the tenant domain it went to (null = the kernel).</summary>
    public IReadOnlyList<(string Kind, string? TenantDomain)> Targets => [.. _calls.Select(c => (c.Kind, c.TenantDomain))];

    public Task PublishOrderTypesAsync(
        string verticalId, IReadOnlyList<OrderTypeDescriptor> descriptors, string? tenantDomain, CancellationToken ct) =>
        Record(OrderTypes, verticalId, descriptors, tenantDomain, ct);

    public Task PublishPermissionsAsync(string verticalId, ModulePermissionSet permissions, string? tenantDomain, CancellationToken ct) =>
        Record(Permissions, verticalId, permissions, tenantDomain, ct);

    private Task Record(string kind, string verticalId, object payload, string? tenantDomain, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _calls.Enqueue((kind, verticalId, payload, tenantDomain));
        return (tenantDomain is null ? Fails(kind) : SiloFails(tenantDomain))
            ? Task.FromException(new HttpRequestException($"The kernel refused {kind}.", null, System.Net.HttpStatusCode.ServiceUnavailable))
            : Task.CompletedTask;
    }
}
