using System.Text.Json;

namespace GeoAssets.Ingestion.Profiles.Bdgd;

/// <summary>
/// XD01-455: the BDGD code domains (ANEEL manual Rev. 5, Annex II — not shipped in the <c>.gdb</c>), loaded once from
/// the embedded <c>bdgd-domains.json</c>, and the fields they decode (<see cref="DomainOf"/>).
/// </summary>
internal static class BdgdDomains
{
    private const string ResourceName = "GeoAssets.Ingestion.Profiles.Bdgd.bdgd-domains.json";

    private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> Domains = new(Load);

    /// <summary>The description of <paramref name="code"/> in <paramref name="domain"/> (codes are case-sensitive; leading zeros of a numeric code are ignored), else <c>null</c>.</summary>
    public static string? Label(string domain, string? code)
    {
        ArgumentNullException.ThrowIfNull(domain);
        var trimmed = code?.Trim();
        if (string.IsNullOrEmpty(trimmed) || !Domains.Value.TryGetValue(domain, out var codes))
            return null;
        if (codes.TryGetValue(trimmed, out var label))
            return label;

        var unpadded = trimmed.TrimStart('0');
        return unpadded.Length != trimmed.Length && trimmed.All(char.IsAsciiDigit)
            ? codes.GetValueOrDefault(unpadded.Length == 0 ? "0" : unpadded)
            : null;
    }

    /// <summary>The domain decoding <paramref name="field"/> (a layer field or a joined <c>{Table}.{Field}</c>), else <c>null</c>.</summary>
    public static string? DomainOf(string field) => field switch
    {
        BdgdFields.StructureType => "TPONNOT",
        "ESTR" => "TESTR",
        "MAT" => "TESTMAT",
        "ALT" => "TESTALT",
        "ESF" => "TESTESF",
        BdgdFields.UnitType => "TUNI",
        "P_N_OPE" => "TNOROPE",
        BdgdFields.TableCtmt + "." + BdgdFields.CircuitTension or BdgdFields.TableCtat + "." + BdgdFields.CircuitTension => "TTEN",
        _ when field.StartsWith("FAS_CON", StringComparison.Ordinal) => "TFASCON",
        _ => null,
    };

    private static Dictionary<string, Dictionary<string, string>> Load()
    {
        using var stream = typeof(BdgdDomains).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded resource '{ResourceName}' is missing.");
        using var document = JsonDocument.Parse(stream);
        if (!document.RootElement.TryGetProperty("domains", out var domains) || domains.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"The embedded resource '{ResourceName}' has no 'domains' object.");

        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var domain in domains.EnumerateObject())
        {
            var codes = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var code in domain.Value.EnumerateObject())
                codes[code.Name] = code.Value.GetString() ?? string.Empty;
            result[domain.Name] = codes;
        }

        return result;
    }
}
