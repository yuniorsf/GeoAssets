using System.Globalization;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Shared.Localization;
using Microsoft.Extensions.Options;
using Xunit;

namespace GeoAssets.Shared.Tests.Localization;

/// <summary>
/// XD01-647: a device host's localization — the culture from the user's choice, else the device, else Spanish, and the Web's
/// translation files read from this assembly's embedded copies.
/// </summary>
public sealed class DeviceLocalizationTests : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

    private sealed class MemoryStore(string? stored = null) : ICulturePreferenceStore
    {
        public string? Stored { get; private set; } = stored;

        public string? Get() => Stored;

        public void Set(string cultureName) => Stored = cultureName;
    }

    private static DeviceCultureService Service(ICulturePreferenceStore store, string device) =>
        new(Options.Create(new LocalizationOptions { DefaultCulture = "es", SupportedCultures = ["es", "en", "pt"] }), store, () => new CultureInfo(device));

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        CultureInfo.CurrentUICulture = _uiCulture;
    }

    [Theory]
    [InlineData(null, "pt-BR", "pt")]
    [InlineData(null, "en-US", "en")]
    [InlineData(null, "fr-FR", "es")]
    [InlineData("en", "pt-BR", "en")]
    public async Task TheCulture_IsTheUsersChoice_ElseTheDevices_ElseSpanish(string? stored, string device, string expected)
    {
        var service = Service(new MemoryStore(stored), device);

        await service.InitAsync();

        service.CurrentCulture.Name.Should().Be(expected);
        CultureInfo.CurrentUICulture.Name.Should().Be(expected);
    }

    [Fact]
    public async Task AChosenCulture_IsKept_AndAnnounced()
    {
        var store = new MemoryStore();
        var service = Service(store, "es-ES");
        var announced = 0;
        service.CultureChanged += (_, _) => announced++;

        await service.SetCultureAsync("pt-BR");

        store.Stored.Should().Be("pt");
        service.CurrentCulture.Name.Should().Be("pt");
        announced.Should().Be(1);
    }

    [Theory]
    [InlineData("es")]
    [InlineData("en")]
    [InlineData("pt")]
    public void EveryLanguageFile_IsEmbedded(string language)
    {
        using var stream = typeof(EmbeddedJsonStringLocalizer).Assembly.GetManifestResourceStream(EmbeddedJsonStringLocalizer.ResourceName(language));

        stream.Should().NotBeNull();
    }

    [Fact]
    public async Task TheLocalizer_FollowsTheCulture_AndAnswersAMissingKeyWithItself()
    {
        var service = Service(new MemoryStore("en"), "en-US");
        var localizer = new EmbeddedJsonStringLocalizer(service);
        var changed = 0;
        localizer.LocalizationChanged += (_, _) => changed++;

        await service.InitAsync();
        var english = localizer["fieldWork.title"];
        await service.SetCultureAsync("pt");
        var portuguese = localizer["fieldWork.title"];

        english.Should().Be("Field work");
        portuguese.Should().NotBe("fieldWork.title").And.NotBe(english);
        localizer["no.such.key"].Should().Be("no.such.key");
        changed.Should().Be(2);
    }

    [Fact]
    public void LocalizationCultures_MatchExactly_ThenByLanguage_ThenTheDefault()
    {
        CultureInfo[] supported = [new("es"), new("en"), new("pt")];

        LocalizationCultures.Resolve("EN", supported, "es").Name.Should().Be("en");
        LocalizationCultures.Resolve("pt-BR", supported, "es").Name.Should().Be("pt");
        LocalizationCultures.Resolve("de", supported, "es").Name.Should().Be("es");
        LocalizationCultures.Resolve(null, supported, "es").Name.Should().Be("es");
    }
}
