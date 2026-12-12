using System.Globalization;
using GeoAssets.Core.Localization;
using Microsoft.Extensions.Options;

namespace GeoAssets.Shared.Localization;

/// <summary>
/// XD01-647: <see cref="ICultureService"/> for a device host (MAUI), which has no <c>localStorage</c> or
/// <c>navigator.language</c> to read: the user's stored choice (<see cref="ICulturePreferenceStore"/>), else the device's
/// culture, else <see cref="LocalizationOptions.DefaultCulture"/> — resolved to a supported one by
/// <see cref="LocalizationCultures.Resolve"/>, as on the Web. <see cref="InitAsync"/> runs once at start-up.
/// </summary>
public sealed class DeviceCultureService : ICultureService
{
    private readonly LocalizationOptions _options;
    private readonly ICulturePreferenceStore _store;
    private readonly Func<CultureInfo> _deviceCulture;

    public event EventHandler? CultureChanged;

    public CultureInfo CurrentCulture { get; private set; }

    public IReadOnlyList<CultureInfo> SupportedCultures { get; }

    public DeviceCultureService(IOptions<LocalizationOptions> options, ICulturePreferenceStore store, Func<CultureInfo> deviceCulture)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(deviceCulture);
        _options = options.Value;
        _store = store;
        _deviceCulture = deviceCulture;
        SupportedCultures = [.. _options.SupportedCultures.Select(c => new CultureInfo(c))];
        CurrentCulture = new CultureInfo(_options.DefaultCulture);
    }

    public Task InitAsync()
    {
        Apply(LocalizationCultures.Resolve(_store.Get() ?? _deviceCulture().Name, SupportedCultures, _options.DefaultCulture));
        return Task.CompletedTask;
    }

    public Task SetCultureAsync(string cultureName)
    {
        var culture = LocalizationCultures.Resolve(cultureName, SupportedCultures, _options.DefaultCulture);
        _store.Set(culture.TwoLetterISOLanguageName);
        Apply(culture);
        return Task.CompletedTask;
    }

    private void Apply(CultureInfo culture)
    {
        CurrentCulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureChanged?.Invoke(this, EventArgs.Empty);
    }
}
