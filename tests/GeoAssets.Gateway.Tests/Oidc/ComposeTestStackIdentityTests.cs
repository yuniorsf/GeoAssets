using System.Text.Json;
using FluentAssertions;
using GeoAssets.Testing.Oidc;
using Xunit;

namespace GeoAssets.Gateway.Tests.Oidc;

/// <summary>
/// XD01-531: the isolated Compose test stack's identity provider (<c>deploy/test/idp/</c>, oidc-server-mock) seeds the same
/// callers as the in-process harness (<see cref="OidcPersonas"/>, XD01-526) — same object ids, organization claims, roles and
/// API audiences — so a suite written against one persona means the same caller in both. Reads the files only (no Docker).
/// </summary>
public sealed class ComposeTestStackIdentityTests
{
    private static readonly string IdpDirectory = Path.Combine(RepositoryRoot(), "deploy", "test", "idp");

    public static TheoryData<string> UserPersonas()
    {
        var data = new TheoryData<string>();
        foreach (var persona in OidcPersonas.All.Where(p => !p.IsApplication)) data.Add(persona.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(UserPersonas))]
    public void EveryUserPersona_IsSeededWithItsIdentityOrganizationAndRoles(string name)
    {
        var persona = OidcPersonas.All.Single(p => string.Equals(p.Name, name, StringComparison.Ordinal));
        var user = Read("users.json").EnumerateArray().SingleOrDefault(u => string.Equals(u.GetProperty("Username").GetString(), name, StringComparison.Ordinal));

        user.ValueKind.Should().Be(JsonValueKind.Object, $"deploy/test/idp/users.json seeds the persona '{name}'");
        user.GetProperty("SubjectId").GetString().Should().Be(persona.Subject);
        var claims = Claims(user);
        claims[OidcClaimTypes.ObjectId].Should().Equal(persona.ObjectId);
        claims[OidcClaimTypes.PreferredUsername].Should().Equal(persona.Email);
        claims[OidcClaimTypes.Name].Should().Equal(persona.DisplayName);
        claims.GetValueOrDefault(OidcClaimTypes.Roles, []).Should().BeEquivalentTo(persona.Roles);
        claims.GetValueOrDefault(OidcClaimTypes.OrganizationId, [])
            .Should().BeEquivalentTo(persona.OrganizationId is { } organization ? [organization.ToString()] : Array.Empty<string>());
        claims[OidcClaimTypes.Scope].Should().Equal(string.Join(' ', persona.Scopes));
        claims[OidcClaimTypes.Version].Should().Equal("2.0");
    }

    [Fact]
    public void EveryPersonaAudience_IsAnApiResourceWithItsUserScope()
    {
        var resources = Read("api-resources.json").EnumerateArray()
            .ToDictionary(
                r => r.GetProperty("Name").GetString()!,
                r => r.GetProperty("Scopes").EnumerateArray().Select(s => s.GetString()).ToList(),
                StringComparer.Ordinal);

        foreach (var persona in OidcPersonas.All)
        {
            resources.Should().ContainKey(persona.Audience, $"the persona '{persona.Name}' calls that API");
            resources[persona.Audience].Should().Contain(
                persona.IsApplication ? $"api://{persona.Audience}/.default" : $"api://{persona.Audience}/{OidcPersonas.AccessScope}");
        }
    }

    [Fact]
    public void TheServiceCaller_IsAClientCredentialsAppWithTheServiceCallerRole()
    {
        var persona = OidcPersonas.ServiceCaller;
        var client = Read("clients.json").EnumerateArray().Single(c => string.Equals(c.GetProperty("ClientId").GetString(), persona.ObjectId, StringComparison.Ordinal));

        client.GetProperty("AllowedGrantTypes").EnumerateArray().Select(g => g.GetString()).Should().Equal("client_credentials");
        client.GetProperty("ClientClaimsPrefix").GetString().Should().BeEmpty("the claims go into the token unprefixed, as Entra's");
        var claims = Claims(client);
        claims[OidcClaimTypes.Roles].Should().Equal(OidcPersonas.ServiceCallerRole);
        claims[OidcClaimTypes.ObjectId].Should().Equal(persona.ObjectId);
        claims[OidcClaimTypes.IdentityType].Should().Equal("app");
    }

    [Fact]
    public void TheWebClient_IsThePublicPkceClientOfTheHarness()
    {
        var client = Read("clients.json").EnumerateArray().Single(c => string.Equals(c.GetProperty("ClientId").GetString(), OidcAudiences.WebClient, StringComparison.Ordinal));

        client.GetProperty("RequirePkce").GetBoolean().Should().BeTrue();
        client.GetProperty("RequireClientSecret").GetBoolean().Should().BeFalse();
        client.GetProperty("AllowedGrantTypes").EnumerateArray().Select(g => g.GetString()).Should().Equal("authorization_code");
    }

    [Fact]
    public void TheMauiClient_IsAPublicPkceClientRedirectingToTheAppScheme_WithTheWebClientsScopes()
    {
        var clients = Read("clients.json").EnumerateArray().ToList();
        var maui = clients.Single(c => string.Equals(c.GetProperty("ClientId").GetString(), OidcAudiences.MauiClient, StringComparison.Ordinal));
        var web = clients.Single(c => string.Equals(c.GetProperty("ClientId").GetString(), OidcAudiences.WebClient, StringComparison.Ordinal));

        maui.GetProperty("RequirePkce").GetBoolean().Should().BeTrue();
        maui.GetProperty("RequireClientSecret").GetBoolean().Should().BeFalse();
        maui.GetProperty("AllowOfflineAccess").GetBoolean().Should().BeTrue();
        maui.GetProperty("AllowedGrantTypes").EnumerateArray().Select(g => g.GetString()).Should().Equal("authorization_code");
        maui.GetProperty("RedirectUris").EnumerateArray().Select(u => u.GetString()).Should().Equal("msauth.com.geoassets.app://auth");
        maui.GetProperty("AllowedScopes").EnumerateArray().Select(s => s.GetString())
            .Should().Equal(web.GetProperty("AllowedScopes").EnumerateArray().Select(s => s.GetString()));
    }

    private static JsonElement Read(string file)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(IdpDirectory, file)));
        return document.RootElement.Clone();
    }

    private static Dictionary<string, List<string>> Claims(JsonElement owner) =>
        owner.GetProperty("Claims").EnumerateArray()
            .GroupBy(c => c.GetProperty("Type").GetString()!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(c => c.GetProperty("Value").GetString()!).ToList(), StringComparer.Ordinal);

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("The tests run from inside the repository.");
    }
}
