using System.Collections.Concurrent;
using System.Globalization;
using GeoAssets.Testing.Oidc;

namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>
/// The running stack as the suite sees it, built once per test run: settings, the IdP, the gateway, <c>docker compose
/// exec</c>, and a run id that keeps what one run creates (silo poles, order ids) apart from every earlier run against the
/// same stack — the suite is re-runnable in one stack session.
/// </summary>
internal sealed class E2EStack : IDisposable
{
    private static readonly Lazy<E2EStack> Shared = new(() => new E2EStack(E2ESettings.FromEnvironment()));

    private readonly ConcurrentDictionary<string, Lazy<Task<string>>> _userIds = new(StringComparer.Ordinal);
    private int _sequence;

    private E2EStack(E2ESettings settings)
    {
        Settings = settings;
        Tokens = new TokenClient(settings);
        Gateway = new Gateway(settings.GatewayUrl);
        Compose = new ComposeCli(settings);
        RunId = Guid.NewGuid().ToString("N")[..8];
    }

    public static E2EStack Instance => Shared.Value;

    public E2ESettings Settings { get; }

    public TokenClient Tokens { get; }

    public Gateway Gateway { get; }

    public ComposeCli Compose { get; }

    /// <summary>Eight hex digits naming this run's own data.</summary>
    public string RunId { get; }

    /// <summary>A name unique within the run (and, with <see cref="RunId"/>, across runs): <c>{prefix}-{run}-{n}</c>.</summary>
    public string NextName(string prefix) =>
        string.Create(CultureInfo.InvariantCulture, $"{prefix}-{RunId}-{Interlocked.Increment(ref _sequence)}");

    /// <summary><paramref name="persona"/>'s token for the kernel API (the gateway's <c>/api/**</c> and the silos).</summary>
    public Task<string> KernelTokenAsync(OidcPersona persona, CancellationToken ct) =>
        Tokens.UserTokenAsync(persona.Name, OidcAudiences.Kernel, ct);

    /// <summary><paramref name="persona"/>'s token for NeutralOperator.Server's own API (<c>/api/v/neutral-operator/**</c>).</summary>
    public Task<string> NeutralOperatorTokenAsync(OidcPersona persona, CancellationToken ct) =>
        Tokens.UserTokenAsync(persona.Name, OidcAudiences.NeutralOperator, ct);

    /// <summary>The <c>GeoAssets.ServiceCaller</c> app's token — what NeutralOperator.Server sends to a ledger.</summary>
    public Task<string> ServiceCallerTokenAsync(CancellationToken ct) => Tokens.ServiceCallerTokenAsync(OidcAudiences.Kernel, ct);

    /// <summary>
    /// <paramref name="persona"/>'s identity record id in the kernel (the <c>UserId</c> every order rule compares: creator,
    /// assignee), as the kernel answers <c>GET /api/identity/me</c> for the persona's token.
    /// </summary>
    public Task<string> UserIdAsync(OidcPersona persona, CancellationToken ct) =>
        _userIds.GetOrAdd(persona.Name, _ => new Lazy<Task<string>>(async () =>
        {
            var me = await Gateway.GetAsync("api/identity/me", await KernelTokenAsync(persona, ct), ct);
            return me.Json?["id"]?.GetValue<string>()
                ?? throw new InvalidOperationException($"No identity record for {persona.Name}: {me}");
        })).Value;

    public void Dispose()
    {
        Tokens.Dispose();
        Gateway.Dispose();
    }
}
