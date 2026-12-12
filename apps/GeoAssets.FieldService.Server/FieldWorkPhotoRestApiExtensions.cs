using System.Security.Cryptography;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Services.Evidence;
using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.FieldWork;
using GeoAssets.Identity.Authentication;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// XD01-652: a field-work order's evidence photos.
/// <list type="bullet">
/// <item><description>
/// <c>POST /api/field-service/orders/{id}/photos?stage=Before|During|After&amp;itemCode=…</c> — or, for a FTTH drop-install
/// order (XD01-653), <c>?slot=CtoConnection|DropAnchorTag|PtoAndOnt|CustomerSignOnGlass</c>, recorded in the order's
/// <c>ftthEvidenceSlots</c> (<see cref="ServiceOrderFtthEvidenceAttributes"/>) instead — the body the signed JPEG
/// itself. Refused when larger than <see cref="FieldWorkEvidenceOptions.MaxPhotoBytes"/> (<c>413</c>), when not a JPEG
/// (<c>415</c>), and when its signature does not verify against the order's evidence key or was made for another order
/// (<c>422</c>). An upload whose bytes the order already holds is answered <c>200</c> with <c>Duplicate: true</c> and
/// changes nothing; a new one is stored (<see cref="IFieldWorkPhotoStore"/>) and named in the order's
/// <c>photoEvidenceStages</c> (<see cref="ServiceOrderPhotoEvidenceAttributes"/>) with one action-log entry, in one
/// transaction, so photo gating on the order's next transition sees it — <c>201</c>.
/// </description></item>
/// <item><description>
/// <c>GET /api/field-service/orders/{id}/evidence-key</c>: the order's evidence key
/// (<see cref="FieldWorkEvidenceKeys"/>), which the device fetches while online and signs the order's photos with offline.
/// </description></item>
/// </list>
/// Both reach an order as the transition route does: the caller's own organization's, or another's its mirrored grant lets
/// it work (<see cref="FieldServiceCrossOrganizationAccess.MayTakeActionAsync"/> with <see cref="OrderAction.Execute"/>,
/// XD01-641); anything else is 404. Without a signing key configured both answer <c>503 field-work.evidence-unconfigured</c>.
/// </summary>
internal static class FieldWorkPhotoRestApiExtensions
{
    public const string EvidenceUnconfiguredCode = "field-work.evidence-unconfigured";
    public const string PhotoInvalidCode = "field-work.photo-invalid";
    public const string PhotoTooLargeCode = "field-work.photo-too-large";
    public const string PhotoNotJpegCode = "field-work.photo-not-jpeg";
    public const string PhotoSignatureInvalidCode = "field-work.photo-signature-invalid";
    public const string PhotoOrderMismatchCode = "field-work.photo-order-mismatch";

    private const int MaxItemCodeLength = 64;

    public static IEndpointRouteBuilder MapFieldWorkPhotoApi(
        this IEndpointRouteBuilder routes,
        string prefix = "/api/field-service/orders")
    {
        routes.MapPost($"{prefix}/{{serviceOrderId}}/photos", UploadAsync)
        .WithName("UploadFieldWorkPhoto")
        .WithSummary("Uploads a signed evidence photo of a field-work order (the JPEG as the body) and names it in the order's photo evidence.")
        .Accepts<byte[]>("image/jpeg")
        .Produces<FieldWorkPhotoUploadResponse>(StatusCodes.Status201Created)
        .Produces<FieldWorkPhotoUploadResponse>()
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status409Conflict)
        .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        routes.MapGet($"{prefix}/{{serviceOrderId}}/evidence-key", GetEvidenceKeyAsync)
        .WithName("GetFieldWorkEvidenceKey")
        .WithSummary("The key the device signs this field-work order's evidence photos with.")
        .Produces<FieldWorkEvidenceKeyResponse>()
        .Produces(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return routes;
    }

    private static async Task<IResult> GetEvidenceKeyAsync(
        string serviceOrderId,
        IServiceOrderRepository serviceOrders,
        [FromServices] FieldServiceCrossOrganizationAccess access,
        IOptions<FieldWorkEvidenceOptions> options,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(options.Value.SigningKey))
            return Unconfigured();

        var order = await FindWorkableAsync(serviceOrderId, serviceOrders, access, ct).ConfigureAwait(false);
        return order is null
            ? Results.NotFound()
            : Results.Ok(new FieldWorkEvidenceKeyResponse(order.Id, KeyOf(options.Value, order)));
    }

    private static async Task<IResult> UploadAsync(
        string serviceOrderId,
        [FromQuery] string? stage,
        [FromQuery] string? itemCode,
        [FromQuery] string? slot,
        HttpRequest request,
        IServiceOrderRepository serviceOrders,
        [FromServices] FieldServiceCrossOrganizationAccess access,
        IFieldWorkPhotoStore photos,
        ICurrentUserAccessor currentUserAccessor,
        ITenantContext tenantContext,
        ServiceOrderDbContext db,
        IOptions<FieldWorkEvidenceOptions> options,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(options.Value.SigningKey))
            return Unconfigured();

        var uploadedBy = (await currentUserAccessor.GetCurrentUserAsync(ct).ConfigureAwait(false))?.ExternalObjectId;
        if (string.IsNullOrEmpty(uploadedBy))
            return Results.Unauthorized();

        if (!TryReadTarget(stage, itemCode, slot, out var target, out var refusal))
            return refusal;

        var existing = await FindWorkableAsync(serviceOrderId, serviceOrders, access, ct).ConfigureAwait(false);
        if (existing is not ServiceOrder order)
            return Results.NotFound();

        if (target.Slot is not null != IsFtth(order))
        {
            return Problem(StatusCodes.Status400BadRequest, PhotoInvalidCode, "The photo's target does not fit the order.",
                "A FTTH drop-install order takes slot photos; any other order takes stage and itemCode.");
        }

        var content = await ReadBodyAsync(request, options.Value.MaxPhotoBytes, ct).ConfigureAwait(false);
        if (content is null)
        {
            return Problem(StatusCodes.Status413PayloadTooLarge, PhotoTooLargeCode, "The photo is too large.",
                $"A photo may be at most {options.Value.MaxPhotoBytes} bytes.");
        }

        if (!IsJpeg(content))
            return Problem(StatusCodes.Status415UnsupportedMediaType, PhotoNotJpegCode, "The photo is not a JPEG.", null);

        var contentHash = Convert.ToHexStringLower(SHA256.HashData(content));
        var stored = await photos.FindByContentHashAsync(order.Id, contentHash, ct).ConfigureAwait(false);
        if (stored is not null)
        {
            return Results.Ok(new FieldWorkPhotoUploadResponse(
                stored.Id, order.Id, stored.Stage?.ToString(), stored.ItemCode, contentHash, Duplicate: true, order.RowVersion,
                stored.Slot?.ToString()));
        }

        var signature = VerifySignature(content, KeyOf(options.Value, order), order.Id);
        if (signature.Descriptor is not { } descriptor)
            return signature.Refusal!;

        var photo = new FieldWorkPhoto(
            Guid.NewGuid(), order.Id, tenantContext.CurrentOrganizationId, order.OrganizationId, target.Stage, target.ItemCode,
            contentHash, descriptor.Signature, content.LongLength, descriptor.CapturedAtUtc, timeProvider.GetUtcNow(), uploadedBy,
            target.Slot);
        return await StoreAsync(order, photo, content, serviceOrders, photos, db, timeProvider, ct).ConfigureAwait(false);
    }

    private static async Task<IResult> StoreAsync(
        ServiceOrder order, FieldWorkPhoto photo, byte[] content, IServiceOrderRepository serviceOrders,
        IFieldWorkPhotoStore photos, ServiceOrderDbContext db, TimeProvider timeProvider, CancellationToken ct)
    {
        var rowVersion = order.RowVersion;
        if (photo.Slot is { } slot)
        {
            ServiceOrderFtthEvidenceAttributes.RecordCapturedSlot(order, slot);
        }
        else
        {
            order.Attributes[ServiceOrderPhotoEvidenceAttributes.EvidenceStagesKey] = ServiceOrderPhotoEvidenceAttributes.WithEvidence(
                order.Attributes, photo.ItemCode!, photo.Stage!.Value, photo.EvidenceSignature);
        }

        order.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
        var entry = new OrderActionLog(OrderAction.Execute, photo.UploadedBy, order.UpdatedAt.Value,
            Comment: photo.Slot is { } named ? $"Photo {named}" : $"Photo {photo.Stage} {photo.ItemCode}", ResultingStatus: order.Status);

        try
        {
            var saved = await FieldWorkOrderWrites.SaveWithActionAsync(
                serviceOrders, db, order, rowVersion, entry, c => photos.AddAsync(photo, content, c), ct).ConfigureAwait(false);

            return Results.Created(
                $"/api/field-service/orders/{Uri.EscapeDataString(order.Id)}/photos/{photo.Id:D}",
                new FieldWorkPhotoUploadResponse(
                    photo.Id, order.Id, photo.Stage?.ToString(), photo.ItemCode, photo.ContentHash, Duplicate: false, saved.RowVersion,
                    photo.Slot?.ToString()));
        }
        catch (ServiceOrderConcurrencyException)
        {
            return Problem(StatusCodes.Status409Conflict, "field-work.order-changed",
                "The order changed while the photo was being recorded. Retry the upload.", null);
        }
    }

    private static async Task<IServiceOrder?> FindWorkableAsync(
        string serviceOrderId, IServiceOrderRepository serviceOrders, FieldServiceCrossOrganizationAccess access, CancellationToken ct)
    {
        var order = await serviceOrders.GetByIdAsync(serviceOrderId, ct).ConfigureAwait(false);
        return order is not null && await access.MayTakeActionAsync(order, OrderAction.Execute, ct).ConfigureAwait(false)
            ? order
            : null;
    }

    private static string KeyOf(FieldWorkEvidenceOptions options, IServiceOrder order) =>
        FieldWorkEvidenceKeys.Derive(options.SigningKey!, order.OrganizationId, order.Id);

    private static bool IsFtth(ServiceOrder order) =>
        string.Equals(order.OrderTypeId, FtthDropInstallOrderTypes.FtthDropInstallId, StringComparison.Ordinal);

    /// <summary>The photo's target: a FTTH evidence <paramref name="slot"/> alone, or a gating stage with its item.</summary>
    private static bool TryReadTarget(string? stage, string? itemCode, string? slot, out PhotoTarget target, out IResult refusal)
    {
        refusal = Results.Empty;
        target = new PhotoTarget(null, null, null);
        if (slot is not null)
        {
            var slotName = Enum.GetNames<FtthEvidenceSlot>().FirstOrDefault(n => string.Equals(n, slot, StringComparison.OrdinalIgnoreCase));
            if (slotName is null || stage is not null || itemCode is not null)
            {
                refusal = Problem(StatusCodes.Status400BadRequest, PhotoInvalidCode, "The photo's slot is invalid.",
                    $"slot must be one of {string.Join(", ", Enum.GetNames<FtthEvidenceSlot>())}, without stage or itemCode.");
                return false;
            }

            target = new PhotoTarget(null, null, Enum.Parse<FtthEvidenceSlot>(slotName));
            return true;
        }

        var stageName = Enum.GetNames<PhotoGatingStage>().FirstOrDefault(n => string.Equals(n, stage, StringComparison.OrdinalIgnoreCase));
        if (stageName is null)
        {
            refusal = Problem(StatusCodes.Status400BadRequest, PhotoInvalidCode, "The photo's stage is required.",
                "stage must be Before, During or After.");
            return false;
        }

        if (string.IsNullOrWhiteSpace(itemCode) || itemCode.Length > MaxItemCodeLength)
        {
            refusal = Problem(StatusCodes.Status400BadRequest, PhotoInvalidCode, "The photo's item code is required.",
                $"itemCode must be 1 to {MaxItemCodeLength} characters.");
            return false;
        }

        target = new PhotoTarget(Enum.Parse<PhotoGatingStage>(stageName), itemCode, null);
        return true;
    }

    /// <summary>The body, or null when it is larger than <paramref name="maxBytes"/> (read no further than one byte past).</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, long maxBytes, CancellationToken ct)
    {
        if (request.ContentLength > maxBytes)
            return null;

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await request.Body.ReadAsync(chunk.AsMemory(), ct).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes)
                return null;
            await buffer.WriteAsync(chunk.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        return buffer.ToArray();
    }

    private static bool IsJpeg(byte[] content) =>
        content.Length >= 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF;

    /// <summary>
    /// The photo's signature descriptor when it verifies with <paramref name="key"/> and was made for
    /// <paramref name="orderId"/>; otherwise the refusal. Its EXIF is untrusted input: one the codec cannot read is refused.
    /// </summary>
    private static SignatureCheck VerifySignature(byte[] content, string key, string orderId)
    {
        EvidenceVerificationResult result;
        EvidenceSignatureDescriptor? descriptor = null;
        try
        {
            result = EvidenceVerificationService.Verify(content, key);
            if (result.IsValid
                && JpegExifImageDescriptionCodec.TryReadImageDescription(content, out var raw)
                && EvidenceSignatureDescriptor.TryParse(raw, out var parsed))
            {
                descriptor = parsed;
            }
        }
        catch (ArgumentException)
        {
            result = new EvidenceVerificationResult(false, "The photo's evidence metadata is malformed.");
        }

        if (!result.IsValid || descriptor is null)
        {
            return new SignatureCheck(null, Problem(StatusCodes.Status422UnprocessableEntity, PhotoSignatureInvalidCode,
                "The photo's signature does not verify.", result.FailureReason));
        }

        if (!string.Equals(descriptor.OrderId, orderId, StringComparison.Ordinal))
        {
            return new SignatureCheck(null, Problem(StatusCodes.Status422UnprocessableEntity, PhotoOrderMismatchCode,
                "The photo was signed for another order.", null));
        }

        return new SignatureCheck(descriptor, null);
    }

    private static IResult Unconfigured() => Problem(StatusCodes.Status503ServiceUnavailable, EvidenceUnconfiguredCode,
        "Field-work evidence is not configured on this server.", "FieldService:Evidence:SigningKey is not set.");

    private static IResult Problem(int status, string code, string title, string? detail) => Results.Problem(
        detail: detail,
        statusCode: status,
        title: title,
        type: code,
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["code"] = code });

    private sealed record PhotoTarget(PhotoGatingStage? Stage, string? ItemCode, FtthEvidenceSlot? Slot);

    private sealed record SignatureCheck(EvidenceSignatureDescriptor? Descriptor, IResult? Refusal);
}
