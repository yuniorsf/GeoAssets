using FluentAssertions;
using GeoAssets.FieldService.Contractors;
using GeoAssets.FieldService.Persistence;
using GeoAssets.Workflow.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GeoAssets.Workflow.EFCore.Tests;

/// <summary>
/// XD01-674: <see cref="EFOrderUsCatalogCodes"/> on its LINQ path (SQLite) — the codes in effect at an instant in the order
/// organization's catalog, one per code with the latest version's description, paged and narrowed in the store, read past the
/// session's tenant filter; and the codes of a list not in effect. The PostgreSQL function behind the same read is proven
/// under a non-owner role by <c>NonOwnerRoleInspectionCommitTests</c>.
/// </summary>
public sealed class EFOrderUsCatalogCodesTests : IAsyncLifetime, IDisposable
{
    private static readonly Guid Distributor = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Contractor = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly DateTime Now = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection;

    public EFOrderUsCatalogCodesTests() => _connection = new SqliteConnection("Data Source=:memory:");

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using var db = NewContext(Distributor);
        await db.Database.EnsureCreatedAsync();
        FieldServiceTestContext.CreateSqliteTables(db);

        var catalog = new EFUsCatalogRepository(FieldServiceTestContext.Over(db));
        foreach (var item in new[]
                 {
                     Item(Distributor, "US-EL-014", "Troca de poste (antiga)", Now.AddYears(-2), Now.AddYears(-1)),
                     Item(Distributor, "US-EL-014", "Troca de poste", Now.AddYears(-1), null),
                     Item(Distributor, "US-EL-020", "Lançamento de cabo", Now.AddYears(-1), null),
                     Item(Distributor, "US-EL-030", "Encerrado", Now.AddYears(-2), Now.AddDays(-1)),
                     Item(Distributor, "US-FUTURO", "Ainda não vigente", Now.AddDays(1), null),
                     Item(Contractor, "US-CT-001", "Catálogo da contratada", Now.AddYears(-1), null),
                 })
        {
            await catalog.AddAsync(item);
        }

        await catalog.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose() => _connection.Dispose();

    private ServiceOrderDbContext NewContext(Guid organizationId) =>
        new(new DbContextOptionsBuilder<ServiceOrderDbContext>().UseSqlite(_connection).Options, new FakeTenantContext(organizationId));

    private static UsCatalogItem Item(Guid organization, string code, string description, DateTime from, DateTime? to) => new()
    {
        OrganizationId = organization,
        ItemCode = code,
        Description = description,
        Unit = "un",
        BaseUsFactor = 1m,
        MonetaryConversionRate = 85m,
        EffectiveFrom = from,
        EffectiveTo = to,
    };

    /// <summary>The codes as a contractor's session reads them: its tenant filter would show it none of the distributor's.</summary>
    private EFOrderUsCatalogCodes AsContractor(out IDisposable lifetime)
    {
        var kernel = NewContext(Contractor);
        lifetime = kernel;
        return new EFOrderUsCatalogCodes(FieldServiceTestContext.Over(kernel));
    }

    [Fact]
    public async Task GetPage_AnswersTheOrderOrganizationsCodesInEffect_OnePerCode_WithTheLatestDescription()
    {
        var codes = AsContractor(out var lifetime);
        using (lifetime)
        {
            var page = await codes.GetPageAsync("order-1", Distributor, null, Now, 1, 50);

            page.TotalCount.Should().Be(2);
            page.Items.Should().Equal(new UsCatalogItemCode("US-EL-014", "Troca de poste"), new UsCatalogItemCode("US-EL-020", "Lançamento de cabo"));
        }
    }

    [Fact]
    public async Task GetPage_IsPagedByCode_AndNarrowedByAPrefix()
    {
        var codes = AsContractor(out var lifetime);
        using (lifetime)
        {
            var second = await codes.GetPageAsync("order-1", Distributor, null, Now, 2, 1);
            var narrowed = await codes.GetPageAsync("order-1", Distributor, "US-EL-02", Now, 1, 50);

            second.TotalCount.Should().Be(2);
            second.Items.Select(c => c.ItemCode).Should().Equal("US-EL-020");
            narrowed.Items.Select(c => c.ItemCode).Should().Equal("US-EL-020");
            narrowed.TotalCount.Should().Be(1);
        }
    }

    [Fact]
    public async Task GetPage_AtAnotherInstant_AnswersTheCodesInEffectThen()
    {
        var codes = AsContractor(out var lifetime);
        using (lifetime)
        {
            var past = await codes.GetPageAsync("order-1", Distributor, null, Now.AddYears(-1).AddDays(-1), 1, 50);

            past.Items.Should().Equal(new UsCatalogItemCode("US-EL-014", "Troca de poste (antiga)"), new UsCatalogItemCode("US-EL-030", "Encerrado"));
        }
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(1, 0)]
    public async Task GetPage_OutsideThePageBounds_Throws(int page, int pageSize)
    {
        var codes = AsContractor(out var lifetime);
        using (lifetime)
        {
            var read = () => codes.GetPageAsync("order-1", Distributor, null, Now, page, pageSize);

            await read.Should().ThrowAsync<ArgumentOutOfRangeException>();
        }
    }

    [Fact]
    public async Task FindUnknown_AnswersTheCodesNotInEffect_InTheirOrder_Once()
    {
        var codes = AsContractor(out var lifetime);
        using (lifetime)
        {
            var unknown = await codes.FindUnknownAsync(
                "order-1", Distributor, ["US-FUTURO", "US-EL-014", "US-CT-001", "US-EL-030", "US-FUTURO", "US-EL-020"], Now);

            unknown.Should().Equal("US-FUTURO", "US-CT-001", "US-EL-030");
        }
    }

    [Fact]
    public async Task FindUnknown_OfNoCodes_IsEmpty()
    {
        var codes = AsContractor(out var lifetime);
        using (lifetime)
            (await codes.FindUnknownAsync("order-1", Distributor, [], Now)).Should().BeEmpty();
    }
}
