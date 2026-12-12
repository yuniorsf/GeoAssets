using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.FieldService.Contractors;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// XD01-645: the caller's organization's US catalog — the versioned items a field-work inspection posts its BoQ lines against
/// (<c>InspectionCommitService</c>), which had no route before: <c>GET /api/field-service/us-catalog</c> (paged in the store,
/// by item code then effective date, <c>itemCode</c> a code prefix), <c>POST</c> a new item or a newer version of one (the
/// version in effect is closed where it starts; a version not after every earlier one is <c>409 us-catalog.version-overlap</c>,
/// <see cref="UsCatalogRules"/>), and <c>PUT {id}</c> to correct one version's text and factors in place. Only the caller's
/// own organization's catalog, as on every FieldService route; its writes require <see cref="FieldServicePermissions.Approve"/>
/// (XD01-655) (<see cref="IUsCatalogRepository"/> is tenant-scoped too); an
/// item of another organization is 404.
/// </summary>
internal static class UsCatalogRestApiExtensions
{
    public const string VersionOverlapCode = "us-catalog.version-overlap";
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 100;

    public static IEndpointRouteBuilder MapUsCatalogApi(this IEndpointRouteBuilder routes, string prefix = "/api/field-service/us-catalog")
    {
        routes.MapGet(prefix, ListAsync)
            .WithName("ListUsCatalog")
            .WithSummary("Lists one page of the caller's organization's US catalog versions.")
            .Produces<PagedResult<UsCatalogEntry>>()
            .Produces(StatusCodes.Status400BadRequest);

        routes.MapPost(prefix, AddAsync)
            .RequireAuthorization(FieldServicePermissions.Approve)
            .WithName("AddUsCatalogVersion")
            .WithSummary("Adds a US catalog item, or a newer version of one, closing the version in effect.")
            .Produces<UsCatalogEntry>(StatusCodes.Status201Created)
            .Produces(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        routes.MapPut($"{prefix}/{{id:guid}}", EditAsync)
            .RequireAuthorization(FieldServicePermissions.Approve)
            .WithName("EditUsCatalogVersion")
            .WithSummary("Corrects one US catalog version's text and factors in place.")
            .Produces<UsCatalogEntry>()
            .Produces(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound);

        return routes;
    }

    private static async Task<IResult> ListAsync(
        IUsCatalogRepository catalog, ITenantContext tenant, string? itemCode, int? page, int? pageSize, CancellationToken ct)
    {
        var pageNumber = page ?? 1;
        var size = pageSize ?? DefaultPageSize;
        if (pageNumber < 1 || size < 1 || size > MaxPageSize)
            return Results.BadRequest($"page must be at least 1 and pageSize between 1 and {MaxPageSize}.");

        var result = await catalog.GetPageAsync(
            tenant.CurrentOrganizationId, string.IsNullOrWhiteSpace(itemCode) ? null : itemCode.Trim(), pageNumber, size, ct).ConfigureAwait(false);
        return Results.Ok(new PagedResult<UsCatalogEntry> { Items = [.. result.Items.Select(UsCatalogEntry.From)], TotalCount = result.TotalCount });
    }

    private static async Task<IResult> AddAsync(
        UsCatalogEntryRequest request, IUsCatalogRepository catalog, ITenantContext tenant, CancellationToken ct)
    {
        if (UsCatalogRules.Refusal(request) is { } refusal)
            return Results.BadRequest(refusal);

        var itemCode = request.ItemCode.Trim();
        var effectiveFrom = DateTime.SpecifyKind(request.EffectiveFrom, DateTimeKind.Utc);
        var versions = (await catalog.GetPageAsync(tenant.CurrentOrganizationId, itemCode, 1, MaxPageSize, ct).ConfigureAwait(false)).Items
            .Where(v => string.Equals(v.ItemCode, itemCode, StringComparison.Ordinal))
            .ToList();
        var plan = UsCatalogRules.PlanNewVersion(versions, effectiveFrom);
        if (plan.Refused)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status409Conflict, type: VersionOverlapCode,
                title: "A new version must take effect after every earlier version of the item.",
                extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = VersionOverlapCode });
        }

        if (plan.ToClose is { } current)
        {
            current.EffectiveTo = effectiveFrom;
            await catalog.UpdateAsync(current, ct).ConfigureAwait(false);
        }

        var item = new UsCatalogItem
        {
            OrganizationId = tenant.CurrentOrganizationId,
            ItemCode = itemCode,
            Description = request.Description?.Trim() ?? string.Empty,
            Unit = request.Unit.Trim(),
            BaseUsFactor = request.BaseUsFactor,
            RegionalMultiplier = request.RegionalMultiplier,
            MonetaryConversionRate = request.MonetaryConversionRate,
            EffectiveFrom = effectiveFrom,
        };
        await catalog.AddAsync(item, ct).ConfigureAwait(false);
        await catalog.SaveChangesAsync(ct).ConfigureAwait(false);
        return Results.Created($"/api/field-service/us-catalog/{item.Id}", UsCatalogEntry.From(item));
    }

    private static async Task<IResult> EditAsync(
        Guid id, UsCatalogEntryEdit edit, IUsCatalogRepository catalog, ITenantContext tenant, CancellationToken ct)
    {
        if (UsCatalogRules.Refusal(edit) is { } refusal)
            return Results.BadRequest(refusal);

        var item = await catalog.GetByIdAsync(id, ct).ConfigureAwait(false);
        if (item is null || item.OrganizationId != tenant.CurrentOrganizationId)
            return Results.NotFound();

        item.Description = edit.Description?.Trim() ?? string.Empty;
        item.Unit = edit.Unit.Trim();
        item.BaseUsFactor = edit.BaseUsFactor;
        item.RegionalMultiplier = edit.RegionalMultiplier;
        item.MonetaryConversionRate = edit.MonetaryConversionRate;
        await catalog.UpdateAsync(item, ct).ConfigureAwait(false);
        await catalog.SaveChangesAsync(ct).ConfigureAwait(false);
        return Results.Ok(UsCatalogEntry.From(item));
    }
}
