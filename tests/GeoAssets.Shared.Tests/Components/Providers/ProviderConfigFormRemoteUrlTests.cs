using System.Net;
using System.Text.Json;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Localization;
using GeoAssets.Core.Models;
using GeoAssets.Core.Providers;
using GeoAssets.Provider.PMTiles.Packs;
using GeoAssets.Provider.PMTiles.Remote;
using GeoAssets.Shared.Components.Providers;
using GeoAssets.Shared.Services;
using GeoAssets.Shared.Tests.Components.ServiceOrders;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.Providers;

/// <summary>
/// XD01-588 — the <c>pmtiles</c> plugin's pack field is <see cref="ProviderConfigField.AcceptsUrl"/>: beside the file
/// picker the connect form takes a remote pack's URL, checked by Core's <see cref="RemoteFileUrl"/> (the rules the reader
/// uses): an accepted one becomes <c>pack_path</c>, a refused one shows why and is kept out of the configuration, and the
/// picker still sets a file. A failed connect says the <see cref="PMTilesRemoteException.Reason"/> in the user's language.
/// </summary>
public sealed class ProviderConfigFormRemoteUrlTests : BunitContext
{
    private const string PathKey = PMTilesPackProviderPlugin.PackPathKey;

    private readonly PickingFilePicker _picker = new();

    public ProviderConfigFormRemoteUrlTests() =>
        Services.AddSingleton<IJsonStringLocalizer>(new KeyLocalizer());

    private IRenderedComponent<ProviderConfigForm> RenderPackForm(ProviderConfig config, bool withNativePicker = true)
    {
        if (withNativePicker) Services.AddSingleton<INativeFilePicker>(_picker);
        return Render<ProviderConfigForm>(p => p
            .Add(f => f.Plugin, new PMTilesPackProviderPlugin())
            .Add(f => f.Config, config));
    }

    private static ProviderConfigField PackField() =>
        new PMTilesPackProviderPlugin().ConfigFields.Single(f => string.Equals(f.Key, PMTilesPackProviderPlugin.PackField, StringComparison.Ordinal));

    private static Task TypeAsync(IRenderedComponent<ProviderConfigForm> form, string text) =>
        form.Find("input.pcf-url").ChangeAsync(new ChangeEventArgs { Value = text });

    [Theory]
    [InlineData("https://tiles.example/packs/city.pmtiles")]
    [InlineData("https://tiles.example/packs/city.pmtiles?X-Amz-Signature=abc")]
    [InlineData("http://localhost:8080/city.pmtiles")]
    public async Task AValidUrl_BecomesThePacksPath(string url)
    {
        var config = new ProviderConfig();
        var form = RenderPackForm(config);

        await TypeAsync(form, url);

        config.Get(PathKey).Should().Be(url);
        PackField().IsProvidedIn(config).Should().BeTrue("Connect reads the pack from its URL");
        form.FindAll(".pcf-url-error").Should().BeEmpty();
        form.Find("input.pcf-url").ClassList.Should().NotContain("is-invalid");
        form.Find("input.pcf-url").GetAttribute("value").Should().Be(url);
    }

    [Theory]
    [InlineData("http://tiles.example/city.pmtiles", "pool.remoteUrl.notSecure")]
    [InlineData("http://10.0.0.5/city.pmtiles", "pool.remoteUrl.notSecure")]
    [InlineData("https://user:secret@tiles.example/city.pmtiles", "pool.remoteUrl.credentials")]
    [InlineData("tiles.example/city.pmtiles", "pool.remoteUrl.notAUrl")]
    public async Task ARefusedUrl_ShowsWhy_AndLeavesTheFieldWithoutAPack(string url, string reason)
    {
        var config = new ProviderConfig();
        var form = RenderPackForm(config);

        await TypeAsync(form, url);

        form.Find(".pcf-url-error").TextContent.Should().Be(reason);
        form.Find("input.pcf-url").ClassList.Should().Contain("is-invalid");
        form.Find("input.pcf-url").GetAttribute("value").Should().Be(url, "what was typed stays to be corrected");
        config.Has(PathKey).Should().BeFalse("a refused URL never reaches the plugin");
        PackField().IsProvidedIn(config).Should().BeFalse();
    }

    [Fact]
    public async Task ARefusedUrl_ReplacesAnAcceptedOne()
    {
        var config = new ProviderConfig();
        var form = RenderPackForm(config);

        await TypeAsync(form, "https://tiles.example/city.pmtiles");
        await TypeAsync(form, "http://tiles.example/city.pmtiles");

        config.Has(PathKey).Should().BeFalse();
        form.Find(".pcf-url-error").TextContent.Should().Be("pool.remoteUrl.notSecure");
    }

    [Fact]
    public async Task ThePathPicker_StillSetsAFile_AndClearsATypedUrl()
    {
        var config = new ProviderConfig();
        _picker.Result = new NativeFilePickResult([], "city.pmtiles", "/data/Inbox/city.pmtiles");
        var form = RenderPackForm(config);
        await TypeAsync(form, "http://tiles.example/city.pmtiles");

        await form.Find("button.pcf-file").ClickAsync(new());

        config.Get(PathKey).Should().Be("/data/Inbox/city.pmtiles");
        config.Get(PMTilesPackProviderPlugin.PackField + "_name").Should().Be("city.pmtiles");
        config.Has(PMTilesPackProviderPlugin.PackField + "_content").Should().BeFalse("the pack is still picked for its path only");
        form.FindAll(".pcf-url-error").Should().BeEmpty();
        form.Find("input.pcf-url").GetAttribute("value").Should().BeEmpty("a file's path is not shown as a URL");
    }

    [Fact]
    public async Task ATypedUrl_ReplacesAPickedFile_AndClearingItKeepsAPickedOne()
    {
        var config = new ProviderConfig();
        _picker.Result = new NativeFilePickResult([], "city.pmtiles", "/data/Inbox/city.pmtiles");
        var form = RenderPackForm(config);

        await TypeAsync(form, "https://tiles.example/city.pmtiles");
        config.Get(PathKey).Should().Be("https://tiles.example/city.pmtiles");

        await form.Find("button.pcf-file").ClickAsync(new());
        await TypeAsync(form, "");

        config.Get(PathKey).Should().Be("/data/Inbox/city.pmtiles", "clearing the URL input drops only a URL");

        await TypeAsync(form, "https://tiles.example/other.pmtiles");

        config.Get(PathKey).Should().Be("https://tiles.example/other.pmtiles");
        config.Has(PMTilesPackProviderPlugin.PackField + "_name").Should().BeFalse("the picked file is no longer the pack");
        form.FindAll(".pcf-file-name").Should().BeEmpty();
    }

    [Fact]
    public void AReconnectedRemotePack_ShowsItsUrl()
    {
        var config = new ProviderConfig(new Dictionary<string, string>(StringComparer.Ordinal) { [PathKey] = "https://tiles.example/city.pmtiles" });

        var form = RenderPackForm(config);

        form.Find("input.pcf-url").GetAttribute("value").Should().Be("https://tiles.example/city.pmtiles");
    }

    [Fact]
    public async Task TheUrlInput_IsOfferedWithoutANativePicker_Too()
    {
        var config = new ProviderConfig();
        var form = RenderPackForm(config, withNativePicker: false);

        form.Find("input[type=file]").GetAttribute("accept").Should().Be(".pmtiles");
        await TypeAsync(form, "https://tiles.example/city.pmtiles");

        config.Get(PathKey).Should().Be("https://tiles.example/city.pmtiles");
    }

    [Fact]
    public void AFieldThatDoesntAcceptAUrl_HasNoUrlInput()
    {
        Services.AddSingleton<INativeFilePicker>(_picker);
        var form = Render<ProviderConfigForm>(p => p
            .Add(f => f.Plugin, new FieldPlugin(new ProviderConfigField("pack", "Pack", ProviderFieldType.BinaryFile, Accept: ".pmtiles", PathOnly: true)))
            .Add(f => f.Config, new ProviderConfig()));

        form.FindAll("input.pcf-url").Should().BeEmpty();
        form.FindAll("button.pcf-file").Should().ContainSingle();
    }

    // ── The connect error (ProviderConnectMessages) ─────────────────────────────────────────────────────────

    [Fact]
    public void AFailedRemoteRead_IsSaidInTheUsersLanguage_ThroughThePluginsWrapper()
    {
        var english = TranslationLocalizer.Load("en");
        var wrapped = new InvalidOperationException("The remote map pack can't be used: …",
            new PMTilesRemoteException(PMTilesRemoteFailure.RangeIgnored, "ignored the Range request", HttpStatusCode.OK));

        ProviderConnectMessages.ConnectError(wrapped, english).Should().Be(english["pool.remoteFile.rangeIgnored"]).And.Contain("206");
        ProviderConnectMessages.ConnectError(new PMTilesRemoteException(PMTilesRemoteFailure.HttpStatus, "answered 403", HttpStatusCode.Forbidden), english)
            .Should().Contain("403");
        ProviderConnectMessages.ConnectError(new PMTilesRemoteException(PMTilesRemoteFailure.Unreachable, "can't be reached"), TranslationLocalizer.Load("pt"))
            .Should().Be(TranslationLocalizer.Load("pt")["pool.remoteFile.unreachable"]);
    }

    [Fact]
    public void AnUntranslatedOrOtherFailure_KeepsItsOwnMessage()
    {
        var failure = new PMTilesRemoteException(PMTilesRemoteFailure.Timeout, "didn't answer within 30 s");

        ProviderConnectMessages.ConnectError(failure, new KeyLocalizer()).Should().Be("didn't answer within 30 s");
        ProviderConnectMessages.ConnectError(new InvalidOperationException("not a pack"), TranslationLocalizer.Load("en")).Should().Be("not a pack");
    }

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    [InlineData("pt")]
    public void EveryRemoteMessage_IsTranslated(string language)
    {
        var strings = TranslationLocalizer.Load(language);
        var keys = Enum.GetValues<RemoteFileUrlProblem>().Select(ProviderConnectMessages.AddressProblemKey).OfType<string>()
            .Concat(Enum.GetValues<PMTilesRemoteFailure>().Select(r => ProviderConnectMessages.RemoteFileFailurePrefix + new PMTilesRemoteException(r, "m").FailureCode))
            .Append(ProviderConnectMessages.UrlPlaceholderKey)
            .ToList();

        keys.Should().HaveCount(3 + Enum.GetValues<PMTilesRemoteFailure>().Length + 1);
        foreach (var key in keys)
            strings[key].Should().NotBe(key, $"'{key}' must be translated in {language}.json");
        strings["pool.remoteFile.httpStatus"].Should().Contain("{0}");
    }

    private sealed class PickingFilePicker : INativeFilePicker
    {
        public NativeFilePickResult? Result { get; set; }

        public Task<NativeFilePickResult?> PickBinaryFileAsync(
            IReadOnlyList<string>? acceptedExtensions = null,
            NativeFilePickContent content = NativeFilePickContent.Bytes,
            CancellationToken ct = default) =>
            Task.FromResult(Result);
    }

    private sealed class FieldPlugin(ProviderConfigField field) : IProviderPlugin
    {
        public string Id => "test";
        public string DisplayName => "Test";
        public string Description => "Test plugin";
        public IReadOnlyList<ProviderConfigField> ConfigFields { get; } = [field];

        public Task<IAssetProvider> CreateAsync(ProviderConfig config, IServiceProvider services, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    /// <summary>The app's own translation file of a language, answering a missing key with the key (as the app does).</summary>
    private sealed class TranslationLocalizer(Dictionary<string, string> strings) : IJsonStringLocalizer
    {
        public string this[string key] => strings.TryGetValue(key, out var value) ? value : key;

        public string GetString(string key, params object[] args) =>
            string.Format(System.Globalization.CultureInfo.InvariantCulture, this[key], args);

        public event EventHandler LocalizationChanged { add { } remove { } }

        public static TranslationLocalizer Load(string language)
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
                directory = directory.Parent;
            var path = Path.Combine(directory!.FullName, "apps", "GeoAssets.Shared", "wwwroot", "i18n", $"{language}.json");
            return new TranslationLocalizer(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!);
        }
    }
}
