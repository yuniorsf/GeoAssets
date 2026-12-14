using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GeoAssets.Core.Models;
using GeoAssets.IpBilling.Models;
using GeoAssets.IpBilling.Recalculation;

namespace GeoAssets.Web.Services.IpBilling.Rest;

/// <summary>
/// <see cref="IInspectionRecalculationRestClient"/> over <c>GeoAssets.IpBilling.Server</c>'s
/// <c>distribuidoras/{id}/inspection-recalculation/*</c> and
/// <c>distribuidoras/{id}/lamp-detail-required-from</c> routes (XD01-320).
/// </summary>
internal sealed class InspectionRecalculationRestClient(HttpClient http) : IInspectionRecalculationRestClient
{
    private sealed record ApplyRequest(string Token);

    private sealed record LampDetailRequiredFromRequest(string? Competencia);

    private sealed record ProblemBody(string? Code, string? Message, InspectionRecalculationPreview? Detail);

    public async Task<InspectionRecalculationPreview> PreviewAsync(Guid distribuidoraId, CancellationToken ct = default)
    {
        var response = await http.PostAsync(
            new Uri($"distribuidoras/{distribuidoraId}/inspection-recalculation/preview", UriKind.Relative), content: null, ct);
        await RestErrors.EnsureSuccessAsync(response, ct);

        return await response.Content.ReadFromJsonAsync<InspectionRecalculationPreview>(ct)
            ?? throw new InvalidOperationException("POST inspection-recalculation/preview returned an empty response.");
    }

    public async Task<InspectionRecalculationRun> ApplyAsync(
        Guid distribuidoraId, string token, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);

        var response = await http.PostAsJsonAsync(
            new Uri($"distribuidoras/{distribuidoraId}/inspection-recalculation/apply", UriKind.Relative),
            new ApplyRequest(token),
            ct);

        if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)
        {
            // The body is read once: a problem without a preview is reported by its message.
            var problem = TryParseProblem(await response.Content.ReadAsStringAsync(ct));
            if (problem?.Detail is { } detail)
            {
                throw response.StatusCode == HttpStatusCode.Conflict
                    ? new InspectionRecalculationStaleException(detail)
                    : new InspectionRecalculationBlockedException(detail);
            }

            if (!string.IsNullOrWhiteSpace(problem?.Message))
            {
                throw new InvalidOperationException(problem.Message);
            }

            response.EnsureSuccessStatusCode();
        }

        await RestErrors.EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<InspectionRecalculationRun>(ct)
            ?? throw new InvalidOperationException("POST inspection-recalculation/apply returned an empty response.");
    }

    private static ProblemBody? TryParseProblem(string body)
    {
        try
        {
            return JsonSerializer.Deserialize<ProblemBody>(body, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<PagedResult<FaturamentoPostingCorrection>> GetCorrectionsPageAsync(
        Guid distribuidoraId, int page, int pageSize, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);

        var body = await http.GetFromJsonAsync<RestPage<FaturamentoPostingCorrection>>(
            string.Create(
                CultureInfo.InvariantCulture,
                $"distribuidoras/{distribuidoraId}/inspection-recalculation/corrections?page={page}&pageSize={pageSize}"),
            ct);
        return RestPage<FaturamentoPostingCorrection>.ToPagedResult(body);
    }

    public async Task SetLampDetailRequiredFromAsync(
        Guid distribuidoraId, string? competencia, CancellationToken ct = default)
    {
        var response = await http.PutAsJsonAsync(
            new Uri($"distribuidoras/{distribuidoraId}/lamp-detail-required-from", UriKind.Relative),
            new LampDetailRequiredFromRequest(competencia),
            ct);
        await RestErrors.EnsureSuccessAsync(response, ct);
    }
}
