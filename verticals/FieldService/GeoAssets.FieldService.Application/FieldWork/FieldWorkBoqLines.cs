using System.Globalization;
using System.Text.Json;
using GeoAssets.FieldService.Contractors;

namespace GeoAssets.FieldService.FieldWork;

/// <summary>
/// XD01-673: the BoQ lines a technician records on a field-work order — the order attribute
/// <see cref="ServiceOrderBoqAttributes.BoqLinesKey"/> (a JSON list of <c>itemCode</c>/<c>quantity</c>) that the
/// inspection posts and the photo gate reads. One line per item code; recorded while the work is in progress.
/// </summary>
public static class FieldWorkBoqLines
{
    /// <summary>At most this many lines on one order.</summary>
    public const int MaxLines = 100;

    /// <summary>The longest item code accepted.</summary>
    public const int MaxItemCodeLength = 64;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The lines in <paramref name="attributes"/>; none when the attribute is missing or unreadable.</summary>
    public static IReadOnlyList<FieldWorkBoqLine> Read(IReadOnlyDictionary<string, string> attributes)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        if (!attributes.TryGetValue(ServiceOrderBoqAttributes.BoqLinesKey, out var json)) return [];
        return TryParse(json, out var lines) ? lines : [];
    }

    /// <summary>
    /// Why <paramref name="json"/> is not an acceptable value of the attribute, or <c>null</c> when it is: a JSON list of
    /// at most <see cref="MaxLines"/> lines, each a non-blank item code of at most <see cref="MaxItemCodeLength"/>
    /// characters with a positive quantity, no item code twice.
    /// </summary>
    public static string? Validate(string? json)
    {
        if (!TryParse(json, out var lines)) return "The BoQ lines are not a list of item codes and quantities.";
        if (lines.Count > MaxLines) return $"An order holds at most {MaxLines} BoQ lines.";

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.ItemCode)) return "A BoQ line has no item code.";
            if (line.ItemCode.Length > MaxItemCodeLength)
                return $"The item code '{line.ItemCode[..MaxItemCodeLength]}…' is longer than {MaxItemCodeLength} characters.";
            if (line.Quantity <= 0)
                return $"The quantity of '{line.ItemCode}' must be greater than zero (was {line.Quantity.ToString(CultureInfo.InvariantCulture)}).";
        }

        var repeated = lines.GroupBy(l => l.ItemCode.Trim(), StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        return repeated is null ? null : $"The item code '{repeated.Key}' is on more than one BoQ line.";
    }

    /// <summary>The attribute value with <paramref name="itemCode"/> at <paramref name="quantity"/>: its line replaced, else appended.</summary>
    public static string Set(IReadOnlyDictionary<string, string> attributes, string itemCode, decimal quantity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(itemCode);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);

        var code = itemCode.Trim();
        var lines = Read(attributes).ToList();
        var at = lines.FindIndex(l => string.Equals(l.ItemCode, code, StringComparison.Ordinal));
        if (at >= 0) lines[at] = new FieldWorkBoqLine(code, quantity);
        else lines.Add(new FieldWorkBoqLine(code, quantity));
        return Serialize(lines);
    }

    /// <summary>The attribute value without <paramref name="itemCode"/>'s line.</summary>
    public static string Remove(IReadOnlyDictionary<string, string> attributes, string itemCode) =>
        Serialize([.. Read(attributes).Where(l => !string.Equals(l.ItemCode, itemCode, StringComparison.Ordinal))]);

    private static string Serialize(IReadOnlyList<FieldWorkBoqLine> lines) => JsonSerializer.Serialize(lines, Json);

    private static bool TryParse(string? json, out IReadOnlyList<FieldWorkBoqLine> lines)
    {
        lines = [];
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            if (JsonSerializer.Deserialize<List<FieldWorkBoqLine?>>(json, Json) is not { } parsed || parsed.Any(l => l is null)) return false;
            lines = parsed.OfType<FieldWorkBoqLine>().ToList();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
