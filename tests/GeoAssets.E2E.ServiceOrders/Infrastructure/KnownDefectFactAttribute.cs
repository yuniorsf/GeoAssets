namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>
/// A scenario a known production defect blocks: it is written against the product as specified and fails today, so it is
/// skipped — naming the defect — unless <c>E2E_INCLUDE_KNOWN_DEFECTS=true</c>, which runs it (red until the defect is fixed;
/// then drop this attribute for <see cref="E2EFactAttribute"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
internal sealed class KnownDefectFactAttribute : FactAttribute
{
    public const string IncludeVariable = "E2E_INCLUDE_KNOWN_DEFECTS";

    public KnownDefectFactAttribute(string defect)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(defect);
        Defect = defect;

        if (!E2ESettings.IsConfigured)
            Skip = E2ESettings.NotConfiguredReason;
        else if (!string.Equals(Environment.GetEnvironmentVariable(IncludeVariable), "true", StringComparison.OrdinalIgnoreCase))
            Skip = $"Blocked by a production defect ({IncludeVariable}=true runs it): {defect}";
    }

    public string Defect { get; }
}
