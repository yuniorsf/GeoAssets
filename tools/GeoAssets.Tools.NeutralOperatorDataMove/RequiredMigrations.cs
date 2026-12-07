namespace GeoAssets.Tools.NeutralOperatorDataMove;

/// <summary>
/// The heads of the two <c>ServiceOrderDbContext</c> chains this tool was built against. Those chains live in the host
/// assemblies (<c>apps/GeoAssets.Server/Migrations</c>, <c>apps/GeoAssets.NeutralOperator.Server/Migrations</c>), which a
/// tool does not reference, so their heads are named here; a database must have applied its head, and
/// <see cref="SchemaPreflight"/> then checks every moved table's columns against the EF model, so a database ahead of
/// this tool fails on its schema rather than losing a column. The vertical's <c>NeutralOperatorDbContext</c> chain is
/// checked exactly, from its own migrations assembly.
/// </summary>
internal static class RequiredMigrations
{
    /// <summary>
    /// The kernel <c>ServiceOrderDbContext</c> chain's last migration this tool runs against (in <c>GeoAssets.Server</c>): the
    /// head but for <see cref="KernelNeutralOperatorTablesDropped"/>.
    /// </summary>
    public const string KernelServiceOrders = "20261206150000_AddTargetLedgerCrossOrganizationChecks";

    /// <summary>
    /// The kernel chain's head (XD01-404): it drops the NeutralOperator tables, the vertical's schema and its history from the
    /// kernel's database once nothing is left in them — so it comes after this tool's <c>remove</c>, and a kernel database that
    /// has applied it has nothing left to move (<see cref="SchemaPreflight"/> refuses, <c>migrations.kernel-tables-dropped</c>).
    /// </summary>
    public const string KernelNeutralOperatorTablesDropped = "20261207120000_DropNeutralOperatorTablesFromKernel";

    /// <summary>NeutralOperator.Server's <c>ServiceOrderDbContext</c> chain's head (in <c>GeoAssets.NeutralOperator.Server</c>).</summary>
    public const string NeutralOperatorServerServiceOrders = "20261206150020_AddServiceOrderTargetIdCheck";

    /// <summary>The history table of both <c>ServiceOrderDbContext</c> chains (EF's default).</summary>
    public const string ServiceOrderHistoryTable = "__EFMigrationsHistory";
}
