using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GeoAssets.Core.Services;

namespace GeoAssets.Shared.Services.FieldWork;

/// <summary>
/// XD01-652: <see cref="IFieldWorkPhotoClient"/> over <c>GeoAssets.FieldService.Server</c>'s
/// <c>/api/field-service/orders/{id}/photos</c> (the JPEG as the body; <c>?stage=&amp;itemCode=</c>, or <c>?slot=</c> for a FTTH order, XD01-653) and <c>/evidence-key</c>, relative to an
/// <see cref="HttpClient"/> whose base address is the orders root — as <see cref="RestFieldWorkTransitionClient"/>.
/// A 4xx answer other than 401, 403, 408, 409 and 429 is the server refusing the photo itself.
/// </summary>
public sealed class RestFieldWorkPhotoClient(HttpClient http) : IFieldWorkPhotoClient
{
    private static readonly JsonSerializerOptions _opts = GeoJsonSerializer.Options;

    private sealed record UploadResponse(Guid PhotoId, string ServiceOrderId, bool Duplicate, byte[] RowVersion);

    private sealed record KeyResponse(string ServiceOrderId, string Key);

    public async Task<FieldWorkPhotoUploadOutcome> UploadAsync(
        string serviceOrderId, FieldWorkPhotoTarget target, byte[] content, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(serviceOrderId);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(content);

        using var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        var query = target.Slot is { } slot
            ? $"slot={Uri.EscapeDataString(slot)}"
            : $"stage={Uri.EscapeDataString(target.Stage ?? string.Empty)}&itemCode={Uri.EscapeDataString(target.ItemCode ?? string.Empty)}";
        var uri = string.Create(CultureInfo.InvariantCulture, $"{Uri.EscapeDataString(serviceOrderId)}/photos?{query}");
        using var response = await http.PostAsync(new Uri(uri, UriKind.Relative), body, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return FieldWorkPhotoUploadOutcome.Failed(await ReasonOfAsync(response, ct).ConfigureAwait(false), IsRefusal(response.StatusCode));

        var answer = await response.Content.ReadFromJsonAsync<UploadResponse>(_opts, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The server answered the photo upload with no body.");
        return FieldWorkPhotoUploadOutcome.Stored(answer.RowVersion, answer.Duplicate);
    }

    public async Task<string?> GetEvidenceKeyAsync(string serviceOrderId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(serviceOrderId);

        using var response = await http.GetAsync(
            new Uri($"{Uri.EscapeDataString(serviceOrderId)}/evidence-key", UriKind.Relative), ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;

        var answer = await response.Content.ReadFromJsonAsync<KeyResponse>(_opts, ct).ConfigureAwait(false);
        return answer?.Key;
    }

    private static bool IsRefusal(HttpStatusCode status) =>
        (int)status is >= 400 and < 500
        && status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.RequestTimeout
            or HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests);

    private static async Task<string> ReasonOfAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var raw = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var fallback = string.Create(CultureInfo.InvariantCulture, $"Upload failed with status {(int)response.StatusCode}.");
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        try
        {
            using var problem = JsonDocument.Parse(raw);
            if (problem.RootElement.ValueKind != JsonValueKind.Object)
                return raw;

            var title = problem.RootElement.TryGetProperty("title", out var t) ? t.GetString() : null;
            var detail = problem.RootElement.TryGetProperty("detail", out var d) ? d.GetString() : null;
            return (title, detail) switch
            {
                ({ } both, { } more) => $"{both} {more}",
                ({ } only, null) => only,
                (null, { } only) => only,
                _ => fallback,
            };
        }
        catch (JsonException)
        {
            return raw;
        }
    }
}
