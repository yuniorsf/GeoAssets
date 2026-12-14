using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Directory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GeoAssets.Workflow.Rest;

/// <summary>
/// A vertical host's <see cref="IIdentityDisplayNameDirectory"/> (XD01-682): the kernel's
/// <c>POST api/identity/display-names</c>, relative to <paramref name="http"/>'s base address — the kernel's root — as
/// <c>GeoAssets.ServiceCaller</c> (a fresh bearer token from <paramref name="tokenProvider"/> when one is registered). The
/// names are a display nicety: a kernel that refuses, fails or doesn't answer in time leaves them unresolved
/// (<see cref="IdentityDisplayNames.Empty"/>, logged at Warning) instead of failing the response that wanted them; only
/// the caller's own cancellation is thrown.
/// </summary>
public sealed partial class RestIdentityDisplayNameDirectory(
    HttpClient http,
    IServiceAuthTokenProvider? tokenProvider = null,
    ILogger<RestIdentityDisplayNameDirectory>? logger = null) : IIdentityDisplayNameDirectory
{
    /// <summary>The kernel's route, relative to its root.</summary>
    public const string Route = "api/identity/display-names";

    private static readonly JsonSerializerOptions _opts = new(JsonSerializerDefaults.Web);

    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    /// <inheritdoc />
    public async Task<IdentityDisplayNames> ResolveAsync(IdentityDisplayNameRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.UserIds.Count == 0 && request.OrganizationIds.Count == 0)
            return IdentityDisplayNames.Empty;

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(Route, UriKind.Relative))
            {
                Content = JsonContent.Create(request, options: _opts),
            };
            if (tokenProvider is not null)
            {
                var token = await tokenProvider.GetAccessTokenAsync(ct).ConfigureAwait(false);
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            using var response = await http.SendAsync(message, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LogUnresolved(_logger, $"the kernel answered {(int)response.StatusCode}");
                return IdentityDisplayNames.Empty;
            }

            var names = await response.Content.ReadFromJsonAsync<IdentityDisplayNames>(_opts, ct).ConfigureAwait(false);
            if (names is null)
                return IdentityDisplayNames.Empty;

            var users = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, name) in names.Users ?? IdentityDisplayNames.Empty.Users)
                users[id] = name;

            return new IdentityDisplayNames(users, names.Organizations ?? IdentityDisplayNames.Empty.Organizations);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogUnresolved(_logger, ex.GetType().Name + ": " + ex.Message);
            return IdentityDisplayNames.Empty;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Display names left unresolved: {Reason}")]
    private static partial void LogUnresolved(ILogger logger, string reason);
}
