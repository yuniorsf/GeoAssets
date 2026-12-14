using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Encodings.Web;
using FluentAssertions;
using GeoAssets.Identity.Authorization.EFCore;
using GeoAssets.Identity.Authorization.EFCore.Repositories;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Identity.Directory;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;
using static GeoAssets.Server.Tests.OrderTargetsApiAssertions;

namespace GeoAssets.Server.Tests.DisplayNames;

/// <summary>
/// XD01-682 — the kernel's <c>POST /api/identity/display-names</c>, the identity directory of the vertical hosts: service
/// principal only, at most <see cref="IdentityDisplayNameRequest.MaxIds"/> ids per collection, answered from the real EF identity
/// repositories in one query per collection whatever the number of ids.
/// </summary>
public sealed class IdentityDisplayNamesEndpointTests : IAsyncLifetime, IDisposable
{
    private const string RolesHeader = "X-Test-Roles";
    private const string ServiceCaller = "GeoAssets.ServiceCaller";
    private const string Route = "/api/identity/display-names";
    private static readonly DateTime CreatedAt = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly QueryCounter _queries = new();
    private readonly List<AppUser> _users = [];
    private readonly List<Organization> _organizations = [];
    private IHost? _host;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using (var db = NewContext(counted: false))
        {
            await db.Database.EnsureCreatedAsync();
            for (var i = 0; i < 3; i++)
                _organizations.Add(new Organization { Name = $"Org {i}", Slug = $"org-{i}", CreatedAt = CreatedAt });
            for (var i = 0; i < 6; i++)
            {
                _users.Add(new AppUser
                {
                    ExternalObjectId = $"oid-{i}",
                    Email = $"user{i}@example.test",
                    DisplayName = i == 5 ? "" : $"User {i}",
                    OrganizationId = _organizations[i % 3].Id,
                    CreatedAt = CreatedAt,
                });
            }

            db.AddRange(_organizations);
            db.AddRange(_users);
            await db.SaveChangesAsync();
        }

        _host = await new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, HeaderAuthenticationHandler>("Test", _ => { });
                    services.AddAuthorization();
                    services.AddScoped(_ => NewContext(counted: true));
                    services.AddSingleton(TimeProvider.System);
                    services.AddScoped<IUserRepository>(sp => new EFUserRepository(sp.GetRequiredService<GeoIdentityDbContext>(), TimeProvider.System));
                    services.AddScoped<IOrganizationRepository>(sp => new EFOrganizationRepository(sp.GetRequiredService<GeoIdentityDbContext>()));
                    services.AddScoped<IIdentityDisplayNameDirectory, RepositoryIdentityDisplayNameDirectory>();
                });
                webHost.Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapIdentityDisplayNamesApi());
                });
            })
            .StartAsync();
        _client = _host.GetTestServer().CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        if (_host is not null)
        {
            await _host.StopAsync();
            _host.Dispose();
        }

        await _connection.DisposeAsync();
    }

    public void Dispose() => _connection.Dispose();

    private GeoIdentityDbContext NewContext(bool counted)
    {
        var options = new DbContextOptionsBuilder<GeoIdentityDbContext>().UseSqlite(_connection);
        if (counted) options.AddInterceptors(_queries);
        return new GeoIdentityDbContext(options.Options);
    }

    private async Task<HttpResponseMessage> PostAsync(object body, string? roles = ServiceCaller)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Path(Route)) { Content = JsonContent.Create(body) };
        if (roles is not null) request.Headers.Add(RolesHeader, roles);
        return await _client.SendAsync(request);
    }

    [Fact]
    public async Task AServiceCaller_GetsTheNamesOfTheUsersAndOrganizationsItAsksFor()
    {
        var body = new
        {
            userIds = new[] { _users[0].Id.ToString(), _users[5].Id.ToString(), "bss-webhook", Guid.NewGuid().ToString() },
            organizationIds = new[] { _organizations[1].Id, Guid.NewGuid() },
        };

        var answer = await (await PostAsync(body)).ReadJsonAsync();

        var users = answer.GetProperty("users");
        users.GetProperty(_users[0].Id.ToString()).GetString().Should().Be("User 0");
        users.GetProperty(_users[5].Id.ToString()).GetString().Should().Be("user5@example.test", "a user without a display name is named by email");
        users.EnumerateObject().Should().HaveCount(2, "an id that names nothing is simply absent");
        var organizations = answer.GetProperty("organizations");
        organizations.GetProperty(_organizations[1].Id.ToString()).GetString().Should().Be("Org 1");
        organizations.EnumerateObject().Should().ContainSingle();
    }

    [Fact]
    public async Task EveryIdOfACollection_IsReadInOneQuery()
    {
        var body = new
        {
            userIds = _users.Select(u => u.Id.ToString()).ToArray(),
            organizationIds = _organizations.Select(o => o.Id).ToArray(),
        };

        var answer = await (await PostAsync(body)).ReadJsonAsync();

        answer.GetProperty("users").EnumerateObject().Should().HaveCount(_users.Count);
        _queries.Count.Should().Be(2, "one query for the users and one for the organizations, never one per id");
    }

    [Fact]
    public async Task NothingToResolve_AnswersEmpty_WithoutAQuery()
    {
        var answer = await (await PostAsync(new { userIds = Array.Empty<string>(), organizationIds = Array.Empty<Guid>() })).ReadJsonAsync();

        answer.GetProperty("users").EnumerateObject().Should().BeEmpty();
        answer.GetProperty("organizations").EnumerateObject().Should().BeEmpty();
        _queries.Count.Should().Be(0);
    }

    [Fact]
    public async Task ExactlyMaxIdsPerCollection_IsAccepted()
    {
        var body = new
        {
            userIds = Enumerable.Range(0, IdentityDisplayNameRequest.MaxIds).Select(_ => Guid.NewGuid().ToString()).ToArray(),
            organizationIds = Enumerable.Range(0, IdentityDisplayNameRequest.MaxIds).Select(_ => Guid.NewGuid()).ToArray(),
        };

        using var response = await PostAsync(body);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task MoreThanMaxUserIds_IsRefused_AsTooMany()
    {
        var body = new
        {
            userIds = Enumerable.Range(0, IdentityDisplayNameRequest.MaxIds + 1).Select(_ => Guid.NewGuid().ToString()).ToArray(),
            organizationIds = Array.Empty<Guid>(),
        };

        using var response = await PostAsync(body);

        await ShouldBeTooManyAsync(response);
        _queries.Count.Should().Be(0);
    }

    [Fact]
    public async Task MoreThanMaxOrganizationIds_IsRefused_AsTooMany()
    {
        var body = new
        {
            userIds = Array.Empty<string>(),
            organizationIds = Enumerable.Range(0, IdentityDisplayNameRequest.MaxIds + 1).Select(_ => Guid.NewGuid()).ToArray(),
        };

        using var response = await PostAsync(body);

        await ShouldBeTooManyAsync(response);
    }

    [Fact]
    public async Task AnAnonymousCaller_IsUnauthorized()
    {
        using var response = await PostAsync(new { userIds = new[] { _users[0].Id.ToString() }, organizationIds = Array.Empty<Guid>() }, roles: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _queries.Count.Should().Be(0);
    }

    [Theory]
    [InlineData("Administrator")]
    [InlineData("Reader,Supervisor")]
    public async Task AUserWithoutTheServiceCallerRole_IsForbidden(string roles)
    {
        using var response = await PostAsync(new { userIds = new[] { _users[0].Id.ToString() }, organizationIds = Array.Empty<Guid>() }, roles);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _queries.Count.Should().Be(0);
    }

    private static async Task ShouldBeTooManyAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, text);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        using var body = JsonDocument.Parse(text);
        body.RootElement.GetProperty("code").GetString().Should().Be("display-names.too-many");
    }

    private sealed class HeaderAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(RolesHeader, out var roles)) return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "caller") };
            claims.AddRange(roles.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(r => new Claim(ClaimTypes.Role, r)));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, "Test")), "Test")));
        }
    }

    private sealed class QueryCounter : DbCommandInterceptor
    {
        private int _count;

        public int Count => _count;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
