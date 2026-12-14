using System.Security.Claims;
using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Recalculation;
using GeoAssets.IpBilling.Repositories;
using Microsoft.AspNetCore.Mvc;

namespace GeoAssets.IpBilling.Server;

/// <summary>
/// Maps a Distribuidora's Fiscalização/Ofício recalculation and its lamp-detail requirement under
/// <c>/api/ip-billing/distribuidoras/{id}</c> (XD01-320):
/// <list type="bullet">
/// <item><c>POST …/inspection-recalculation/preview</c> — what applying would do; changes nothing.</item>
/// <item><c>POST …/inspection-recalculation/apply</c> <c>{ token }</c> — applies the previewed
/// result in one transaction: 409 <c>recalculation.stale</c> when it changed since the preview,
/// 422 <c>recalculation.blocked</c> while it has errors.</item>
/// <item><c>GET …/inspection-recalculation/corrections</c> — the audit rows, newest first, paged.</item>
/// </list>
/// all three with <see cref="LedgerPermission"/>, and <c>PUT …/lamp-detail-required-from</c>
/// <c>{ competencia }</c> (a "yyyy-MM" or <c>null</c>) with <see cref="ReferencePermission"/>.
/// </summary>
internal static class IpBillingInspectionRecalculationRestApiExtensions
{
    public const string LedgerPermission = "ip-billing:ledger-manual";
    public const string ReferencePermission = "ip-billing:reference-manage";

    internal sealed record ApplyRequest(string? Token);

    internal sealed record LampDetailRequiredFromRequest(string? Competencia);

    internal sealed record RecalculationProblem<T>(string Code, string Message, T Detail);

    public static void MapInspectionRecalculationApi(RouteGroupBuilder group)
    {
        MapPreviewAndApply(group);
        MapCorrections(group);
        MapLampDetailRequiredFrom(group);
    }

    private static void MapPreviewAndApply(RouteGroupBuilder group)
    {
        group.MapPost("/distribuidoras/{id:guid}/inspection-recalculation/preview", async (
            Guid id,
            [FromServices] IInspectionRecalculationService service,
            CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await service.PreviewAsync(id, ct).ConfigureAwait(false));
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
        }).RequireAuthorization(LedgerPermission);

        group.MapPost("/distribuidoras/{id:guid}/inspection-recalculation/apply", async (
            Guid id,
            [FromBody] ApplyRequest req,
            ClaimsPrincipal caller,
            [FromServices] IInspectionRecalculationService service,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Token)) return Results.BadRequest(new { message = "'token' is required." });

            try
            {
                var run = await service
                    .ApplyAsync(id, req.Token, IpBillingRestApiExtensions.CallerId(caller), ct).ConfigureAwait(false);
                return Results.Ok(run);
            }
            catch (KeyNotFoundException)
            {
                return Results.NotFound();
            }
            catch (InspectionRecalculationStaleException ex)
            {
                return Results.Conflict(new RecalculationProblem<InspectionRecalculationPreview?>(
                    "recalculation.stale", ex.Message, ex.Current));
            }
            catch (InspectionRecalculationBlockedException ex)
            {
                return Results.UnprocessableEntity(new RecalculationProblem<InspectionRecalculationPreview?>(
                    "recalculation.blocked", ex.Message, ex.Preview));
            }
        }).RequireAuthorization(LedgerPermission);
    }

    private static void MapCorrections(RouteGroupBuilder group)
    {
        group.MapGet("/distribuidoras/{id:guid}/inspection-recalculation/corrections", async (
            Guid id,
            int? page,
            int? pageSize,
            [FromServices] IInspectionRecalculationService service,
            CancellationToken ct) =>
        {
            if (!IpBillingDistribuidoraRestApiExtensions.TryResolvePaging(page, pageSize, out var resolvedPage, out var resolvedPageSize))
            {
                return Results.BadRequest(new
                {
                    message = $"'page' and 'pageSize' must be at least 1 ('pageSize' is capped at {IpBillingDistribuidoraRestApiExtensions.MaxPageSize}).",
                });
            }

            var result = await service.GetCorrectionsPageAsync(id, resolvedPage, resolvedPageSize, ct).ConfigureAwait(false);
            return Results.Ok(new IpBillingDistribuidoraRestApiExtensions.PageResponse<FaturamentoPostingCorrection>(
                result.Items, result.TotalCount, resolvedPage, resolvedPageSize));
        }).RequireAuthorization(LedgerPermission);
    }

    private static void MapLampDetailRequiredFrom(RouteGroupBuilder group)
    {
        group.MapPut("/distribuidoras/{id:guid}/lamp-detail-required-from", async (
            Guid id,
            [FromBody] LampDetailRequiredFromRequest req,
            [FromServices] IDistribuidoraRepository repo,
            CancellationToken ct) =>
        {
            var competencia = string.IsNullOrWhiteSpace(req.Competencia) ? null : req.Competencia.Trim();
            if (competencia is not null && !LampDetailRequirement.IsValidCompetencia(competencia))
            {
                return Results.BadRequest(new { message = $"'{competencia}' is not a valid 'yyyy-MM' competência." });
            }

            var distribuidora = await repo.GetByIdAsync(id, ct).ConfigureAwait(false);
            if (distribuidora is null) return Results.NotFound();

            distribuidora.LampDetailRequiredFrom = competencia;
            await repo.UpdateAsync(distribuidora, ct).ConfigureAwait(false);
            await repo.SaveChangesAsync(ct).ConfigureAwait(false);
            return Results.NoContent();
        }).RequireAuthorization(ReferencePermission);
    }
}
