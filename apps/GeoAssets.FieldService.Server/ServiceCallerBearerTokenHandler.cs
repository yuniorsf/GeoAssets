using System.Net.Http.Headers;
using GeoAssets.Identity.Authentication;

namespace GeoAssets.FieldService.Server;

/// <summary>
/// Authenticates an outbound request to the kernel as this host's <c>GeoAssets.ServiceCaller</c> service principal
/// (XD01-560): a fresh bearer token from the registered <see cref="IServiceAuthTokenProvider"/> on every request — the same
/// token the chassis' kernel clients (<c>AddKernelServiceCallerClients</c>) and <c>RestGeoCoreClient</c> send. Without a
/// provider (<c>ServiceAuth:Enabled</c> false) the request goes out unauthenticated, as theirs do, and the kernel answers 401.
/// A token that cannot be acquired fails the request with <see cref="ServiceCallerTokenUnavailableException"/>.
/// </summary>
internal sealed class ServiceCallerBearerTokenHandler(IServiceAuthTokenProvider? tokenProvider = null) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (tokenProvider is not null)
        {
            string token;
            try
            {
                token = await tokenProvider.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new ServiceCallerTokenUnavailableException(ex);
            }

            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
