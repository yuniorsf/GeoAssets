using System.Globalization;

namespace GeoAssets.Provider.Shapefile.Tests;

/// <summary>
/// Sets the current culture (and UI culture) until disposed, then restores the previous ones. The culture is the
/// calling flow's own (it flows with the <see cref="ExecutionContext"/>), so tests using it stay parallel-safe:
/// <c>using var _ = CultureScope.Use(new CultureInfo("pt-BR"));</c>.
/// </summary>
internal sealed class CultureScope : IDisposable
{
    private readonly CultureInfo _culture;
    private readonly CultureInfo _uiCulture;

    private CultureScope(CultureInfo culture)
    {
        (_culture, _uiCulture) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = culture;
    }

    public static CultureScope Use(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        return new CultureScope(culture);
    }

    public void Dispose() => (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (_culture, _uiCulture);
}
