using GeoAssets.Core.Interfaces;
using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.Oficio;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Mvc;

namespace GeoAssets.IpBilling.Server;

/// <summary>
/// Maps the Ofício upload/calculate/validate/supersede REST endpoints under
/// <c>/api/ip-billing/oficio</c> (XD01-186) — exposes XD01-185's
/// <see cref="IOficioCalculationService"/> over REST. Mirrors
/// <see cref="IpBillingFiscalizacaoRestApiExtensions"/>'s shape, per this ticket's own
/// description, plus the supersede endpoint for the duplicate-número correction path — see that
/// type's doc comment for why this lives in <c>GeoAssets.IpBilling.Server</c> rather than the
/// ticket's own stale <c>apps/GeoAssets.Server/...</c> path text.
///
/// Upload is a raw <c>multipart/form-data</c> file plus an optional
/// <c>numeroPrefeitura</c> query parameter — <see cref="OficioWorkbookRow"/> has no
/// NumeroPrefeitura column (it's document-level metadata, not a per-row value), so it travels
/// as a separate request parameter rather than a spreadsheet cell. Supersede is a thin wrapper
/// over <see cref="IOficioCalculationService.SupersedeAsync"/>: <c>POST .../{orderId}/supersede</c>
/// releases THAT order's claim on its current número, freeing it for a corrective re-upload on
/// a different order.
/// </summary>
internal static class IpBillingOficioRestApiExtensions
{
    internal sealed record OficioCalculateRequest(string? PerformedBy);

    internal sealed record OficioValidateRequest(string? PerformedBy);

    internal sealed record OficioSupersedeRequest(string? PerformedBy);

    /// <summary>The 409 body of a duplicate número, with the município's name and the existing order's title (XD01-683).</summary>
    internal sealed record DuplicateNumeroResponse(
        string Message,
        Guid MunicipioId,
        string NumeroPrefeitura,
        string ExistingServiceOrderId,
        string? MunicipioName = null,
        string? ExistingOrderTitle = null);

    public static void MapOficioApi(RouteGroupBuilder group)
    {
        MapUpload(group);
        MapCalculate(group);
        MapValidate(group);
        MapSupersede(group);
        MapHeader(group);
    }

    private static void MapUpload(RouteGroupBuilder group)
    {
        group.MapPost("/oficio/{orderId}/upload", async (
            string orderId,
            string? numeroPrefeitura,
            HttpRequest req,
            [FromServices] IWorkbookReader workbookReader,
            [FromServices] IOficioCalculationService calcService,
            CancellationToken ct) =>
        {
            if (!req.HasFormContentType) return Results.BadRequest(new { message = "Expected multipart/form-data with a file." });

            var form = await req.ReadFormAsync(ct).ConfigureAwait(false);
            var file = form.Files.Count > 0 ? form.Files[0] : null;
            if (file is null) return Results.BadRequest(new { message = "No file was uploaded." });

            using var stream = file.OpenReadStream();
            var rawRows = workbookReader.ReadRows(stream);
            var parseResult = OficioWorkbookRowParser.Parse(rawRows);
            if (parseResult.Errors.Count > 0) return Results.BadRequest(new { errors = parseResult.Errors });

            try
            {
                var count = await calcService.UploadAsync(orderId, numeroPrefeitura, parseResult.Rows, ct).ConfigureAwait(false);
                return Results.Ok(new { lineCount = count });
            }
            catch (InspectionLampDetailRequiredException ex)
            {
                // XD01-320: one row error per line without lamp detail, the shape of a parse error.
                return Results.BadRequest(new
                {
                    message = ex.Message,
                    errors = ex.Missing.Select(m => new OficioUploadRowError(
                        m.RowNumber ?? 0, OficioWorkbookRowParser.LampTypeColumn,
                        $"Lamp type and wattage are required from competência {ex.RequiredFrom}.")).ToList(),
                });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { message = ex.Message });
            }
            catch (DuplicateOficioNumeroException ex)
            {
                return Results.Conflict(new DuplicateNumeroResponse(
                    ex.Message, ex.MunicipioId, ex.NumeroPrefeitura, ex.ExistingServiceOrderId, ex.MunicipioName, ex.ExistingOrderTitle));
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { message = ex.Message });
            }
        })
            .DisableAntiforgery();
    }

    private static void MapCalculate(RouteGroupBuilder group)
    {
        group.MapPost("/oficio/{orderId}/calculate", async (
            string orderId,
            [FromBody] OficioCalculateRequest? req,
            [FromServices] IOficioCalculationService calcService,
            CancellationToken ct) =>
        {
            try
            {
                var result = await calcService.CalculateStoredAsync(orderId, req?.PerformedBy, ct).ConfigureAwait(false);
                return Results.Ok(result);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { message = ex.Message });
            }
            catch (InvalidServiceOrderTransitionException ex)
            {
                return Results.BadRequest(new { from = ex.From, to = ex.To });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { message = ex.Message });
            }
        });
    }

    private static void MapValidate(RouteGroupBuilder group)
    {
        group.MapPost("/oficio/{orderId}/validate", async (
            string orderId,
            [FromBody] OficioValidateRequest? req,
            [FromServices] IOficioCalculationService calcService,
            CancellationToken ct) =>
        {
            try
            {
                var result = await calcService.ValidateAsync(orderId, req?.PerformedBy, ct).ConfigureAwait(false);
                return Results.Ok(result);
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { message = ex.Message });
            }
            catch (InspectionLampDetailRequiredException ex)
            {
                return Results.UnprocessableEntity(LampDetailRequiredProblem.From(ex));
            }
            catch (InspectionLampNotInChartException ex)
            {
                // The request itself is well-formed; the município's lamp chart is what is
                // incomplete — 422 so the UI can tell "fix the chart" apart from a bad request.
                return Results.UnprocessableEntity(new InspectionConversionProblem(
                    "lamp-not-in-chart", ex.Message, ex.Code.ToString(), ex.WattageW));
            }
            catch (InspectionStandardWattageUnavailableException ex)
            {
                return Results.UnprocessableEntity(new InspectionConversionProblem(
                    "standard-wattage-unavailable", ex.Message, null, null));
            }
            catch (InvalidServiceOrderTransitionException ex)
            {
                return Results.BadRequest(new { from = ex.From, to = ex.To });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { message = ex.Message });
            }
        });
    }

    private static void MapSupersede(RouteGroupBuilder group)
    {
        group.MapPost("/oficio/{orderId}/supersede", async (
            string orderId,
            [FromBody] OficioSupersedeRequest? req,
            [FromServices] IOficioCalculationService calcService,
            CancellationToken ct) =>
        {
            try
            {
                await calcService.SupersedeAsync(orderId, req?.PerformedBy, ct).ConfigureAwait(false);
                return Results.NoContent();
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { message = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { message = ex.Message });
            }
        });
    }

    /// <summary>
    /// <c>GET .../{orderId}/header</c> (XD01-689): the stored header — chiefly the número — for the detail screen to show
    /// on open, without a calculation. 404 when the order isn't visible to the caller, isn't an Ofício or has no header
    /// yet. Like the sibling routes, it names no permission: the host's fallback policy (an authenticated caller) applies.
    /// </summary>
    private static void MapHeader(RouteGroupBuilder group)
    {
        group.MapGet("/oficio/{orderId}/header", async (
            string orderId,
            [FromServices] IOficioCalculationService calcService,
            CancellationToken ct) =>
        {
            var header = await calcService.GetHeaderAsync(orderId, ct).ConfigureAwait(false);
            return header is null
                ? Results.NotFound(new { message = $"No Ofício header for order '{orderId}'." })
                : Results.Ok(header);
        });
    }
}
