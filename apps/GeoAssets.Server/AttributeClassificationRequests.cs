using System.Text.Json;
using GeoAssets.Core.Classification;

namespace GeoAssets.Server;

/// <summary>
/// <c>POST {prefix}/asset-types/{assetTypeId}/classify</c> (XD01-502): the class breaks and per-class counts of one custom
/// attribute over the asset type's features in the caller's scope, computed by the host's
/// <see cref="IAttributeClassificationQuery"/> (the PostGIS one, composed by the <c>postgres-spatial</c> module) — never
/// from the organization catalog, so a distributor silo's millions of features never leave the database. The same image
/// serves the kernel and the silos (the gateway routes by <c>X-Tenant-Domain</c>).
/// <list type="bullet">
///   <item><b>Body.</b> An <see cref="AttributeClassificationRequest"/> (<c>field</c>, <c>method</c> —
///   <c>uniqueValues|equalInterval|quantiles</c> — and optional <c>classes</c>, <c>maxCategories</c>); answered with an
///   <see cref="AttributeClassification"/>.</item>
///   <item><b>Refusals.</b> <c>400</c> <see cref="InvalidRequestProblemCode"/> for a body that is not a request or a
///   request <see cref="AttributeClassificationRequest.FindDefect"/> refuses (its <c>defect</c>); <c>400</c>
///   <see cref="NonNumericProblemCode"/> for a numeric method over a field with a value that is not a number;
///   <c>501</c> <see cref="UnavailableProblemCode"/> on a host without a classification store; <c>504</c>
///   <see cref="TimeoutProblemCode"/> when the store's read runs past its limit. A caller that went away gets nothing.</item>
/// </list>
/// </summary>
public static class AttributeClassificationRequests
{
    /// <summary>The problem code of a body that is not a valid classification request.</summary>
    public const string InvalidRequestProblemCode = "classification.invalid-request";

    /// <summary>The problem code of a numeric classification over a field that is not numeric.</summary>
    public const string NonNumericProblemCode = "classification.non-numeric";

    /// <summary>The problem code of a host without an <see cref="IAttributeClassificationQuery"/>.</summary>
    public const string UnavailableProblemCode = "classification.unavailable";

    /// <summary>The problem code of a classification that ran past the store's time limit.</summary>
    public const string TimeoutProblemCode = "classification.timeout";

    /// <summary>Classifies the request in <paramref name="http"/>'s body over <paramref name="assetTypeId"/>'s features.</summary>
    public static async Task<IResult> ClassifyAsync(HttpContext http, string assetTypeId, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);
        var ct = http.RequestAborted;

        if (http.RequestServices.GetService<IAttributeClassificationQuery>() is not { } query)
        {
            return Problem(
                StatusCodes.Status501NotImplemented,
                "Attribute classification unavailable",
                "This host has no attribute classification store.",
                UnavailableProblemCode);
        }

        // A client gone while the body is still read is the same abort as one during the store read (XD01-502).
        try
        {
            var request = await ReadRequestAsync(http.Request, options, ct).ConfigureAwait(false);
            if (request is null)
            {
                return Problem(
                    StatusCodes.Status400BadRequest, "Invalid classification request", "The body is not a classification request.", InvalidRequestProblemCode);
            }

            if (request.FindDefect(assetTypeId) is { } defect)
            {
                return Problem(
                    StatusCodes.Status400BadRequest,
                    "Invalid classification request",
                    $"The classification request is invalid: {defect}.",
                    InvalidRequestProblemCode,
                    new(StringComparer.Ordinal) { ["defect"] = defect.ToString() });
            }

            return Results.Json(await query.ClassifyAsync(assetTypeId, request, ct).ConfigureAwait(false), options);
        }
        catch (NonNumericAttributeException ex)
        {
            return Problem(
                StatusCodes.Status400BadRequest,
                "Attribute is not numeric",
                ex.Message,
                NonNumericProblemCode,
                new(StringComparer.Ordinal) { ["field"] = ex.Field, ["nonNumericCount"] = ex.NonNumericCount, ["totalCount"] = ex.TotalCount });
        }
        catch (TimeoutException ex)
        {
            return Problem(StatusCodes.Status504GatewayTimeout, "Attribute classification timed out", ex.Message, TimeoutProblemCode);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Results.Empty;
        }
    }

    /// <summary>The body's request; <c>null</c> when it is empty or not one (malformed JSON, a missing <c>field</c>/<c>method</c>, an unknown method name).</summary>
    private static async Task<AttributeClassificationRequest?> ReadRequestAsync(HttpRequest request, JsonSerializerOptions options, CancellationToken ct)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<AttributeClassificationRequest>(request.Body, options, ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IResult Problem(int statusCode, string title, string detail, string code, Dictionary<string, object?>? extensions = null)
    {
        extensions ??= new Dictionary<string, object?>(StringComparer.Ordinal);
        extensions["code"] = code;
        return Results.Problem(statusCode: statusCode, title: title, detail: detail, extensions: extensions);
    }
}
