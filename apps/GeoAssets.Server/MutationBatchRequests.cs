using System.Security.Claims;
using System.Text.Json;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Messaging.Events;
using GeoAssets.Core.Services;
using GeoAssets.Workflow.Hosting;

namespace GeoAssets.Server;

/// <summary>
/// <c>POST {prefix}/mutation-batches</c> (XD01-229, XD01-500): one batch of feature mutations, applied whole or not at all.
/// <list type="bullet">
///   <item><b>Under which organization.</b> The caller's own (token claim or membership): a body naming another one is
///   <c>403</c> <see cref="OrganizationMismatchProblemCode"/>, never applied there. A caller without an organization —
///   a <c>GeoAssets.ServiceCaller</c> service principal (FieldService's <c>IGeoCoreClient</c>) — applies it under the
///   organization the batch names, as the saga's consumer does (<see cref="AssetMutationBatchApplyHandler"/>); any other
///   organization-less caller may only name none.</item>
///   <item><b>Atomically.</b> An organization's batch goes through the host's <see cref="IAssetMutationBatchApplier"/> —
///   the PostgreSQL one: every mutation and the batch's idempotency record in one transaction, the tiles it dirtied and
///   the organization's cached catalog refreshed only after the commit, the same path as the saga's. A batch that fails
///   leaves nothing applied and is not recorded, so the same <c>BatchId</c> can be sent again; one already applied
///   answers its recorded result. A batch of the shared catalog (no organization) is applied the same way through the
///   host's <see cref="ISharedMutationBatchApplier"/> (XD01-507), the shared catalog's cached copies of its features
///   re-read after the commit. Only a host with neither applier (not on PostgreSQL) applies it over the request's catalog
///   one mutation at a time, as before.</item>
///   <item><b>Refusals.</b> A business failure is a problem with <see cref="RejectedProblemCode"/>, the
///   <see cref="AssetMutationBatchRejectionCodes"/> <c>reasonCode</c> and <c>applied: false</c>: <c>404</c> for a mutation
///   naming a feature the catalog doesn't hold, <c>400</c> otherwise. An invalid feature id stays
///   <see cref="FeatureIdentifierTranslationExtensions"/>'s <c>400 feature.invalid-id</c> (XD01-498).</item>
/// </list>
/// </summary>
public static class MutationBatchRequests
{
    /// <summary>The problem code of a batch naming an organization other than the caller's.</summary>
    public const string OrganizationMismatchProblemCode = "mutation-batch.organization-mismatch";

    /// <summary>The problem code of a batch refused as a whole for a business failure.</summary>
    public const string RejectedProblemCode = "mutation-batch.rejected";

    /// <summary>Applies the batch in <paramref name="http"/>'s body; see <see cref="MutationBatchRequests"/>.</summary>
    public static async Task<IResult> ApplyAsync(HttpContext http, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        var ct = http.RequestAborted;
        var services = http.RequestServices;

        var batch = await JsonSerializer.DeserializeAsync<AssetMutationBatchRequestedEvent>(http.Request.Body, options, ct).ConfigureAwait(false);
        if (batch is null) return Results.BadRequest("Invalid mutation batch.");

        var callerOrganization = services.GetService<ITenantContext>()?.CurrentOrganizationId ?? Guid.Empty;
        if (OrganizationOf(http.User, callerOrganization, batch.OrganizationId) is not { } organizationId)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Mutation batch for another organization",
                detail: "A mutation batch is applied under the caller's organization; this one names another.",
                extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = OrganizationMismatchProblemCode });
        }

        var scoped = batch with { OrganizationId = organizationId };
        try
        {
            return Results.Json(await ApplyScopedAsync(services, scoped, ct).ConfigureAwait(false), options);
        }
        catch (Exception ex) when (ReasonCodeOf(ex) is { } reasonCode)
        {
            return Results.Problem(
                statusCode: string.Equals(reasonCode, AssetMutationBatchRejectionCodes.FeatureNotFound, StringComparison.Ordinal)
                    ? StatusCodes.Status404NotFound
                    : StatusCodes.Status400BadRequest,
                title: "Mutation batch refused; nothing was applied",
                detail: string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message,
                extensions: new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["code"] = RejectedProblemCode,
                    ["reasonCode"] = reasonCode,
                    ["applied"] = false,
                });
        }
    }

    /// <summary>
    /// Applies <paramref name="batch"/> (its organization already decided): an organization's through the host's
    /// <see cref="IAssetMutationBatchApplier"/>, the shared catalog's through its <see cref="ISharedMutationBatchApplier"/>
    /// (XD01-507) — each whole or not at all; on a host with neither, item by item over the request's catalog.
    /// </summary>
    private static Task<AssetBatchAppliedEvent> ApplyScopedAsync(IServiceProvider services, AssetMutationBatchRequestedEvent batch, CancellationToken ct)
    {
        if (batch.OrganizationId != Guid.Empty && services.GetService<IAssetMutationBatchApplier>() is { } organizationApplier)
            return organizationApplier.ApplyAsync(batch, ct);

        if (batch.OrganizationId == Guid.Empty && services.GetService<ISharedMutationBatchApplier>() is { } sharedApplier)
            return sharedApplier.ApplySharedAsync(batch, ct);

        return new IdempotentMutationBatchApplier(
                services.GetRequiredService<IAssetProvider>(),
                services.GetRequiredService<IAppliedMutationBatchStore>(),
                services.GetRequiredService<TimeProvider>())
            .ApplyAsync(batch, ct);
    }

    /// <summary>
    /// The organization the batch is applied under, or <c>null</c> when the caller may not apply it there:
    /// <paramref name="callerOrganization"/> when the caller has one (the batch naming none or the same); for a caller
    /// without one, the batch's own organization when the caller is a service principal, else none (the shared catalog).
    /// </summary>
    internal static Guid? OrganizationOf(ClaimsPrincipal user, Guid callerOrganization, Guid batchOrganization)
    {
        ArgumentNullException.ThrowIfNull(user);

        if (callerOrganization != Guid.Empty)
            return batchOrganization == Guid.Empty || batchOrganization == callerOrganization ? callerOrganization : null;

        if (batchOrganization == Guid.Empty) return Guid.Empty;
        return user.IsInRole(GeoAuthorizationHandler.ServiceCallerAppRole) ? batchOrganization : null;
    }

    /// <summary>The rejection's <see cref="AssetMutationBatchRejectionCodes"/> code for a business failure; <c>null</c> otherwise (rethrown).</summary>
    private static string? ReasonCodeOf(Exception exception) => exception switch
    {
        AssetMutationFeatureNotFoundException or KeyNotFoundException => AssetMutationBatchRejectionCodes.FeatureNotFound,
        GeoFeatureAttributeValidationException or GeoFeatureGeometryMismatchException => AssetMutationBatchRejectionCodes.ValidationFailed,
        NotSupportedException => AssetMutationBatchRejectionCodes.Unsupported,
        ArgumentException => AssetMutationBatchRejectionCodes.InvalidBatch,
        _ => null,
    };
}
