using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.Persistence;
using GeoAssets.FieldService.Server;
using GeoAssets.Identity.Authentication;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Workflow;
using GeoAssets.Workflow.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace GeoAssets.FieldService.Server.Tests;

/// <summary>
/// XD01-645: the organization's US catalog routes over a real (SQLite) FieldService store — paged reads of its own catalog,
/// a new item, a newer version closing the one in effect, an overlapping version refused, and a correction in place.
/// </summary>
public sealed class UsCatalogApiTests : IAsyncLifetime, IDisposable
{
    private static readonly Guid Coelba = Guid.Parse("c0e1ba00-0000-4000-8000-000000000645");
    private static readonly Guid Other = Guid.Parse("07e70000-0000-4000-8000-000000000645");
    private const string Prefix = "/api/field-service/us-catalog";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private TestServer _server = null!;

    private sealed class NoOpAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        var host = await new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddRouting();
                    HeaderPermissionAuthorization.AddTo(services);
                    services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, NoOpAuthenticationHandler>("Test", _ => { });
                    services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
                    services.AddHttpContextAccessor();
                    services.AddScoped<ICurrentUserAccessor>(sp => new ClaimsPrincipalCurrentUserAccessor(
                        () => sp.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>().HttpContext?.User,
                        new ClaimMapping { ObjectIdClaimTypes = ["oid"], OrganizationIdClaimTypes = ["org_id"] }));
                    services.AddScoped<ITenantContext, TokenClaimTenantContext>();
                    services.AddDbContext<ServiceOrderDbContext>(options => options
                        .UseSqlite(_connection)
                        .ReplaceService<IModelCustomizer, RowVersionDefaultModelCustomizer>());
                    services.AddFieldServicePersistence((options, connection) => options.UseSqlite(connection));
                    services.AddSingleton(TimeProvider.System);
                });
                webHost.Configure(app =>
                {
                    using (var scope = app.ApplicationServices.CreateScope())
                    {
                        scope.ServiceProvider.GetRequiredService<ServiceOrderDbContext>().Database.EnsureCreated();
                        FieldServiceSqliteSchema.Create(scope.ServiceProvider.GetRequiredService<FieldServiceDbContext>());
                    }

                    app.Use(async (ctx, next) =>
                    {
                        if (ctx.Request.Headers.TryGetValue("X-Test-Org-Id", out var org))
                            ctx.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("org_id", org.ToString()), new Claim("oid", "oid-supervisor")], "TestScheme"));
                        await next();
                    });
                    app.UseRouting();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapUsCatalogApi());
                });
            })
            .StartAsync();
        _server = host.GetTestServer();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose()
    {
        _server?.Dispose();
        _connection.Dispose();
    }

    private HttpClient Client(Guid organization)
    {
        var client = _server.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Org-Id", organization.ToString());
        return client;
    }

    private static UsCatalogEntryRequest Request(string code, int year, decimal factor = 2m) =>
        new(code, $"{code} work", "un", factor, 1.1m, 10m, new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc));

    private static Task<HttpResponseMessage> AddAsync(HttpClient client, UsCatalogEntryRequest request) =>
        client.PostAsJsonAsync(new Uri(Prefix, UriKind.Relative), request, Json);

    private static async Task<PagedResult<UsCatalogEntry>> PageAsync(HttpClient client, string query = "") =>
        (await client.GetFromJsonAsync<PagedResult<UsCatalogEntry>>(new Uri(Prefix + query, UriKind.Relative), Json))!;

    [Fact]
    public async Task ANewItem_IsStored_AndListedOnlyForItsOrganization()
    {
        using var coelba = Client(Coelba);
        using var other = Client(Other);

        var created = await AddAsync(coelba, Request("US-EL-014", 2026));
        await AddAsync(other, Request("US-EL-999", 2026));

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var page = await PageAsync(coelba);
        page.TotalCount.Should().Be(1);
        page.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            ItemCode = "US-EL-014", Unit = "un", BaseUsFactor = 2m, RegionalMultiplier = 1.1m, MonetaryConversionRate = 10m, EffectiveTo = (DateTime?)null,
        });
    }

    [Fact]
    public async Task ANewerVersion_ClosesTheOneInEffect_WhereItStarts()
    {
        using var client = Client(Coelba);
        await AddAsync(client, Request("US-EL-014", 2025));

        var newer = await AddAsync(client, Request("US-EL-014", 2026, factor: 3m));

        newer.StatusCode.Should().Be(HttpStatusCode.Created);
        var versions = (await PageAsync(client, "?itemCode=US-EL")).Items;
        versions.Select(v => v.BaseUsFactor).Should().Equal(2m, 3m);
        versions[0].EffectiveTo.Should().Be(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        versions[1].EffectiveTo.Should().BeNull();
    }

    [Fact]
    public async Task AVersionNotAfterTheLatest_IsAConflict_AndChangesNothing()
    {
        using var client = Client(Coelba);
        await AddAsync(client, Request("US-EL-014", 2026));

        var earlier = await AddAsync(client, Request("US-EL-014", 2025));

        earlier.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var problem = JsonDocument.Parse(await earlier.Content.ReadAsStringAsync());
        problem.RootElement.GetProperty("code").GetString().Should().Be(UsCatalogRestApiExtensions.VersionOverlapCode);
        (await PageAsync(client)).Items.Should().ContainSingle().Which.EffectiveTo.Should().BeNull();
    }

    [Fact]
    public async Task AVersion_IsCorrectedInPlace_ButNotAnotherOrganizations()
    {
        using var coelba = Client(Coelba);
        using var other = Client(Other);
        var created = (await (await AddAsync(coelba, Request("US-EL-014", 2026))).Content.ReadFromJsonAsync<UsCatalogEntry>(Json))!;
        var edit = new UsCatalogEntryEdit("Corrected", "m", 4m, 1m, 12m);

        var mine = await coelba.PutAsJsonAsync(new Uri($"{Prefix}/{created.Id}", UriKind.Relative), edit, Json);
        var theirs = await other.PutAsJsonAsync(new Uri($"{Prefix}/{created.Id}", UriKind.Relative), edit with { Unit = "x" }, Json);

        mine.StatusCode.Should().Be(HttpStatusCode.OK);
        theirs.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await PageAsync(coelba)).Items.Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            Description = "Corrected", Unit = "m", BaseUsFactor = 4m, MonetaryConversionRate = 12m, EffectiveFrom = created.EffectiveFrom,
        });
    }

    [Fact]
    public async Task TheCatalog_IsReadOnePageAtATime()
    {
        using var client = Client(Coelba);
        foreach (var code in new[] { "A-1", "A-2", "A-3", "B-1" })
            await AddAsync(client, Request(code, 2026));

        var second = await PageAsync(client, "?page=2&pageSize=2");
        var filtered = await PageAsync(client, "?itemCode=A-");

        second.TotalCount.Should().Be(4);
        second.Items.Select(i => i.ItemCode).Should().Equal("A-3", "B-1");
        filtered.TotalCount.Should().Be(3);
    }

    [Theory]
    [InlineData("", "un", 1)]
    [InlineData("US-1", "", 1)]
    [InlineData("US-1", "un", 0)]
    public async Task AnInvalidItem_Is400(string code, string unit, int factor)
    {
        using var client = Client(Coelba);

        var response = await AddAsync(client, new UsCatalogEntryRequest(code, null, unit, factor, 1m, 1m, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AnOutOfRangePage_Is400()
    {
        var response = await Client(Coelba).GetAsync(new Uri($"{Prefix}?pageSize=101", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task TheCatalogsWrites_NeedTheApprovalPermission_ItsReadsDoNot()
    {
        using var supervisor = Client(Coelba);
        var created = (await (await AddAsync(supervisor, Request("US-EL-014", 2026))).Content.ReadFromJsonAsync<UsCatalogEntry>(Json))!;
        using var member = Client(Coelba);
        member.DefaultRequestHeaders.Add(HeaderPermissionAuthorization.Header, "serviceorders:view");

        var add = await AddAsync(member, Request("US-EL-015", 2026));
        var edit = await member.PutAsJsonAsync(new Uri($"{Prefix}/{created.Id}", UriKind.Relative), new UsCatalogEntryEdit("x", "m", 9m, 1m, 1m), Json);
        var page = await PageAsync(member);

        add.StatusCode.Should().Be(HttpStatusCode.Forbidden, "XD01-655");
        edit.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        page.Items.Should().ContainSingle().Which.BaseUsFactor.Should().Be(2m, "nothing was changed, and reading needs no permission");
    }
}
