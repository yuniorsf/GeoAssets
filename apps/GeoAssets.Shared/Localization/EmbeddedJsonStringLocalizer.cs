using System.Globalization;
using System.Reflection;
using System.Text.Json;
using GeoAssets.Core.Localization;

namespace GeoAssets.Shared.Localization;

/// <summary>
/// XD01-647: <see cref="IJsonStringLocalizer"/> for a device host (MAUI), reading the same translation files the Web loads
/// over HTTP (<c>wwwroot/i18n/{language}.json</c>), embedded in this assembly as <see cref="ResourceName"/>. It follows
/// <see cref="ICultureService.CultureChanged"/>: each change loads that language (cached) and raises
/// <see cref="LocalizationChanged"/>. A missing key answers the key itself, as on the Web.
/// </summary>
public sealed class EmbeddedJsonStringLocalizer : IJsonStringLocalizer
{
    private static readonly Assembly ResourceAssembly = typeof(EmbeddedJsonStringLocalizer).Assembly;

    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _cache = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();
    private IReadOnlyDictionary<string, string> _current = new Dictionary<string, string>(StringComparer.Ordinal);

    public event EventHandler? LocalizationChanged;

    public EmbeddedJsonStringLocalizer(ICultureService cultureService)
    {
        ArgumentNullException.ThrowIfNull(cultureService);
        Load(cultureService.CurrentCulture);
        cultureService.CultureChanged += (_, _) =>
        {
            Load(cultureService.CurrentCulture);
            LocalizationChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    /// <summary>The manifest resource holding <paramref name="language"/>'s translations.</summary>
    public static string ResourceName(string language) => $"GeoAssets.Shared.i18n.{language}.json";

    public string this[string key] => GetString(key);

    public string GetString(string key, params object[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (!_current.TryGetValue(key, out var value)) return key;
        return args.Length > 0 ? string.Format(CultureInfo.CurrentCulture, value, args) : value;
    }

    private void Load(CultureInfo culture)
    {
        var language = culture.TwoLetterISOLanguageName;
        lock (_lock)
        {
            if (!_cache.TryGetValue(language, out var translations))
            {
                translations = Read(language);
                _cache[language] = translations;
            }

            _current = translations;
        }
    }

    private static Dictionary<string, string> Read(string language)
    {
        using var stream = ResourceAssembly.GetManifestResourceStream(ResourceName(language));
        if (stream is null) return new Dictionary<string, string>(StringComparer.Ordinal);

        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }
}
