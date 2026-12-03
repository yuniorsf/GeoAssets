using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GeoAssets.Core.Models;
using GeoAssets.Core.Services;
using GeoAssets.Identity.Authentication;
using GeoAssets.Workflow.Targets;

namespace GeoAssets.Workflow.Rest;

/// <summary>
/// HTTP implementation of <see cref="ISourceAssetTypeReader"/> (XD01-566) over <c>GET /api/geoassets/asset-types</c>, relative to
/// <paramref name="http"/>'s base address — the kernel's root — for a kernel order, or to <paramref name="gateway"/>'s with the
/// silo's <c>X-Tenant-Domain</c> for an order whose source is a silo (ADR-003 D2, like <see cref="RestTargetLedgerClient"/>).
/// Every request carries a fresh <c>GeoAssets.ServiceCaller</c> bearer token from <paramref name="tokenProvider"/> when one is
/// registered: the asset types are catalog metadata read on the vertical's behalf, the same for every caller, and the service
/// caller is accepted by the kernel and by every silo (ADR-003 D2).
/// <para>A transport failure, a time-out, any non-success answer (an authentication failure included) or an unreadable body
/// → <see cref="SourceAssetTypesUnavailableException"/>; so is a silo source on a host configured with no gateway.</para>
/// </summary>
public sealed class RestSourceAssetTypeReader(
    HttpClient http, IServiceAuthTokenProvider? tokenProvider = null, HttpClient? gateway = null) : ISourceAssetTypeReader
{
    /// <summary>The kernel's (and every silo's) asset-type route, relative to its root.</summary>
    public const string AssetTypesPath = "api/geoassets/asset-types";

    private static readonly JsonSerializerOptions _opts = GeoJsonSerializer.Options;

    public async Task<IReadOnlyList<AssetType>> GetAssetTypesAsync(string? sourceTenantDomain, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        HttpClient client;
        try
        {
            client = SiloRoute.ClientFor(http, gateway, sourceTenantDomain);
        }
        catch (InvalidOperationException ex)
        {
            throw new SourceAssetTypesUnavailableException(ex.Message, ex);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(AssetTypesPath, UriKind.Relative));
        SiloRoute.Address(request, sourceTenantDomain);
        try
        {
            if (tokenProvider is not null)
            {
                var token = await tokenProvider.GetAccessTokenAsync(ct).ConfigureAwait(false);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new SourceAssetTypesUnavailableException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{CatalogOf(sourceTenantDomain)} answered {(int)response.StatusCode} {response.ReasonPhrase} for its asset types."));
            }

            return await response.Content.ReadFromJsonAsync<List<AssetType>>(_opts, ct).ConfigureAwait(false)
                ?? throw new SourceAssetTypesUnavailableException($"{CatalogOf(sourceTenantDomain)} answered no asset types.");
        }
        catch (HttpRequestException ex)
        {
            throw new SourceAssetTypesUnavailableException($"{CatalogOf(sourceTenantDomain)} is unreachable.", ex);
        }
        catch (JsonException ex)
        {
            throw new SourceAssetTypesUnavailableException($"{CatalogOf(sourceTenantDomain)} answered asset types this host cannot read.", ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new SourceAssetTypesUnavailableException($"{CatalogOf(sourceTenantDomain)} did not answer in time.", ex);
        }
    }

    /// <summary>"The kernel's catalog" or "The catalog of 'coelba.local'", for messages.</summary>
    private static string CatalogOf(string? tenantDomain) =>
        tenantDomain is null ? "The kernel's catalog" : $"The catalog of '{tenantDomain}'";
}
