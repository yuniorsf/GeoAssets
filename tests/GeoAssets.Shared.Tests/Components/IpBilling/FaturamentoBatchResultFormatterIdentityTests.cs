using GeoAssets.IpBilling.FaturamentoLedger;
using GeoAssets.IpBilling.UI.Components;
using GeoAssets.Shared.Tests.TestSupport;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.IpBilling;

/// <summary>
/// XD01-686: a skipped line of <see cref="FaturamentoBatchResultFormatter.Summarize"/> names its município — the skip's
/// own name (with <c>/UF</c>), else the caller's label for its id, else the unknown text — and never shows a raw GUID.
/// </summary>
public class FaturamentoBatchResultFormatterIdentityTests
{
    private static readonly Guid MunicipioId = new("3c4d5e6f-7a8b-4c9d-8e0f-1a2b3c4d5e6f");

    private static FaturamentoBatchResult Skipped(FaturamentoBatchSkip skip) => new([], [skip]);

    [Fact]
    public void ASkipWithItsMunicipiosNameAndUf_IsNamedNameSlashUf()
    {
        var skip = new FaturamentoBatchSkip(MunicipioId, "2026-03", "Faturamento inexistente") { MunicipioName = "Salvador", MunicipioUf = "BA" };

        var message = FaturamentoBatchResultFormatter.Summarize(Skipped(skip), _ => "Resolver label", "Unknown");

        Assert.Contains("Salvador/BA", message, StringComparison.Ordinal);
        Assert.DoesNotContain("Resolver label", message, StringComparison.Ordinal);
        Assert.DoesNotContain(MunicipioId.ToString(), message, StringComparison.OrdinalIgnoreCase);
        Assert.False(VisibleTextAssertions.HasRawGuid(message));
    }

    [Fact]
    public void ASkipWithANameButNoUf_IsNamedByTheNameAlone()
    {
        var skip = new FaturamentoBatchSkip(MunicipioId, "2026-03", "x") { MunicipioName = "Salvador" };

        Assert.Equal("Salvador", FaturamentoBatchResultFormatter.MunicipioText(skip));
    }

    [Fact]
    public void ASkipWithoutAName_IsNamedByTheCallersLabel()
    {
        var skip = new FaturamentoBatchSkip(MunicipioId, "2026-04", "Faturamento já cadastrado");
        Guid? asked = null;

        var message = FaturamentoBatchResultFormatter.Summarize(Skipped(skip), id =>
        {
            asked = id;
            return "Feira de Santana (BA)";
        }, "Unknown");

        Assert.Equal(MunicipioId, asked);
        Assert.Contains("Feira de Santana (BA)", message, StringComparison.Ordinal);
        Assert.Contains("2026-04", message, StringComparison.Ordinal);
        Assert.False(VisibleTextAssertions.HasRawGuid(message));
    }

    [Fact]
    public void ASkipNobodyNames_IsTheUnknownText_NeverItsId()
    {
        var skip = new FaturamentoBatchSkip(MunicipioId, "2026-04", "Faturamento já cadastrado");

        var message = FaturamentoBatchResultFormatter.Summarize(Skipped(skip), _ => null, "Município desconhecido");

        Assert.Contains("Município desconhecido", message, StringComparison.Ordinal);
        Assert.False(VisibleTextAssertions.HasRawGuid(message));
    }

    [Fact]
    public void ALabelThatIsItselfAGuid_IsNotAName()
    {
        var skip = new FaturamentoBatchSkip(MunicipioId, "2026-04", "x");

        var message = FaturamentoBatchResultFormatter.Summarize(Skipped(skip), id => id.ToString(), "Unknown");

        Assert.Contains("Unknown", message, StringComparison.Ordinal);
        Assert.False(VisibleTextAssertions.HasRawGuid(message));
    }

    [Fact]
    public void WithoutALabelOrUnknownText_TheDefaultUnknownTextIsUsed()
    {
        var skip = new FaturamentoBatchSkip(MunicipioId, "2026-04", "x");

        var message = FaturamentoBatchResultFormatter.Summarize(Skipped(skip));

        Assert.Contains(FaturamentoBatchResultFormatter.DefaultUnknownMunicipio, message, StringComparison.Ordinal);
        Assert.False(VisibleTextAssertions.HasRawGuid(message));
    }

    [Fact]
    public void ASkipReasonNamingAGuid_IsShortened()
    {
        var skip = new FaturamentoBatchSkip(MunicipioId, "2026-04", $"Order '{MunicipioId}' holds this competência.") { MunicipioName = "Salvador", MunicipioUf = "BA" };

        var message = FaturamentoBatchResultFormatter.Summarize(Skipped(skip));

        Assert.Contains("#3c4d5e6f", message, StringComparison.Ordinal);
        Assert.False(VisibleTextAssertions.HasRawGuid(message));
    }
}
