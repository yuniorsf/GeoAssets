using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using GeoAssets.E2E.ServiceOrders.Infrastructure;
using GeoAssets.Testing.Oidc;

namespace GeoAssets.E2E.ServiceOrders;

/// <summary>
/// Scenario 1 (strategy §4, assertion 1): the stack's IdP issues RS256 tokens per persona with the claims the hosts read, and
/// NeutralOperator.Server — reached through the gateway — admits only a valid token of its own audience, and only a caller
/// its permissions allow.
/// </summary>
[Trait("Category", "E2E")]
[Trait("SubCategory", "ServiceOrder")]
public sealed class TokenAndAudienceTests
{
    private static E2EStack Stack => E2EStack.Instance;

    [E2EFact]
    public async Task Every_persona_gets_an_RS256_token_of_the_NeutralOperator_audience_with_its_claims()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        OidcPersona[] personas =
        [
            OidcPersonas.CemarOperator, OidcPersonas.CoelbaOperator, OidcPersonas.NeutralOperatorReviewer, OidcPersonas.UnauthorizedCaller,
        ];

        foreach (var persona in personas)
        {
            var token = await Stack.NeutralOperatorTokenAsync(persona, cts.Token);
            var (header, claims) = Decode(token);

            header["alg"]!.GetValue<string>().Should().Be("RS256", "the IdP signs with its RSA key ({0})", persona.Name);
            (header["kid"]?.GetValue<string>()).Should().NotBeNullOrEmpty("the key id the hosts look up in the JWKS");
            claims["aud"]!.GetValue<string>().Should().Be(OidcAudiences.NeutralOperator);
            claims["oid"]!.GetValue<string>().Should().Be(persona.ObjectId);
            claims["iss"]!.GetValue<string>().Should().EndWith("/v2.0");
            (claims["org_id"]?.GetValue<string>()).Should().Be(persona.OrganizationId?.ToString("D"), "{0}'s organization claim", persona.Name);
        }
    }

    [E2EFact]
    public async Task NeutralOperator_admits_its_own_audience_only_and_only_permitted_callers()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var orders = new NeutralOperatorOrders(Stack);
        var route = await orders.RouteAsync(cts.Token);

        var cemar = await Stack.NeutralOperatorTokenAsync(OidcPersonas.CemarOperator, cts.Token);
        (await Stack.Gateway.GetAsync(route, cemar, cts.Token)).Status.Should().Be(HttpStatusCode.OK);

        (await Stack.Gateway.GetAsync(route, token: null, cts.Token)).Status
            .Should().Be(HttpStatusCode.Unauthorized, "no token");

        var kernelAudience = await Stack.KernelTokenAsync(OidcPersonas.CemarOperator, cts.Token);
        (await Stack.Gateway.GetAsync(route, kernelAudience, cts.Token)).Status
            .Should().Be(HttpStatusCode.Unauthorized, "a token for the kernel's API is not one for NeutralOperator's");

        (await Stack.Gateway.GetAsync(route, Tampered(cemar), cts.Token)).Status
            .Should().Be(HttpStatusCode.Unauthorized, "a token whose signature does not verify");

        var nobody = await Stack.NeutralOperatorTokenAsync(OidcPersonas.UnauthorizedCaller, cts.Token);
        (await Stack.Gateway.GetAsync(route, nobody, cts.Token)).Status
            .Should().Be(HttpStatusCode.Forbidden, "a signed-in caller without serviceorders:read");
    }

    /// <summary>The token with one character of its signature changed: well formed, signed by nobody.</summary>
    private static string Tampered(string token)
    {
        var last = token[^2];
        return string.Concat(token.AsSpan(0, token.Length - 2), last == 'A' ? "B" : "A", token.AsSpan(token.Length - 1));
    }

    private static (JsonObject Header, JsonObject Claims) Decode(string token)
    {
        var parts = token.Split('.');
        parts.Should().HaveCount(3, "a JWS compact token");
        return (Part(parts[0]), Part(parts[1]));

        static JsonObject Part(string segment)
        {
            var base64 = segment.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
            return JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(base64)))!.AsObject();
        }
    }
}
