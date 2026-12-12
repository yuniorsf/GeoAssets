using System.Globalization;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Shared.Localization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-647: MAUI's localization as <c>MauiProgram</c> composes it — the device culture service and the embedded JSON
/// localizer, both singletons — resolves a known key in the device's language once <c>WebApp</c> initializes the culture.
/// </summary>
public sealed class MauiLocalizationCompositionTests : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

    private sealed class NoChoice : ICulturePreferenceStore
    {
        public string? Get() => null;

        public void Set(string cultureName) { }
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        CultureInfo.CurrentUICulture = _uiCulture;
    }

    [Theory]
    [InlineData("en-GB", "Field work")]
    [InlineData("es-AR", "Trabajo de campo")]
    public async Task TheLocalizer_ResolvesAKnownKey_InTheDevicesLanguage(string device, string expected)
    {
        var services = new ServiceCollection();
        services.Configure<LocalizationOptions>(opts =>
        {
            opts.DefaultCulture = "es";
            opts.SupportedCultures = ["es", "en", "pt"];
        });
        services.AddSingleton<ICulturePreferenceStore, NoChoice>();
        services.AddSingleton(sp => new DeviceCultureService(
            sp.GetRequiredService<IOptions<LocalizationOptions>>(), sp.GetRequiredService<ICulturePreferenceStore>(), () => new CultureInfo(device)));
        services.AddSingleton<ICultureService>(sp => sp.GetRequiredService<DeviceCultureService>());
        services.AddSingleton<IJsonStringLocalizer, EmbeddedJsonStringLocalizer>();
        using var provider = services.BuildServiceProvider();

        var localizer = provider.GetRequiredService<IJsonStringLocalizer>();
        await provider.GetRequiredService<DeviceCultureService>().InitAsync();

        localizer["fieldWork.title"].Should().Be(expected);
    }
}
