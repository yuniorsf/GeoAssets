using System.Globalization;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Identity.Authentication;
using GeoAssets.MAUI.Pages;
using GeoAssets.MAUI.Services.Identity;
using GeoAssets.Shared.Localization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-664: the sign-in page reads its text from the localizer (<c>login.*</c>), so it is in the device's language like
/// the rest of the app — it was always Spanish. The configuration problem it reports keeps its own text (it names a
/// setting) after the localized prefix. The router's own texts in <c>WebApp</c> (authorizing, page not found) too.
/// </summary>
public sealed class MauiLoginLocalizationTests : IDisposable
{
    private const string NotConfigured = "AzureAdCiamMaui:ClientId is not set.";
    private static readonly Uri BaseUrl = new("https://gateway.test");
    private const string Scope = "api://x/access_as_user";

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
    [InlineData("en-US", "Geospatial asset management", "Sign in with Microsoft", "Access is restricted to authorized users.")]
    [InlineData("es-AR", "Gestión de activos geoespaciales", "Ingresar con Microsoft", "El acceso está restringido a usuarios autorizados.")]
    [InlineData("pt-BR", "Gestão de ativos geoespaciais", "Entrar com a Microsoft", "O acesso é restrito a usuários autorizados.")]
    public async Task ThePage_IsInTheDevicesLanguage(string device, string subtitle, string signIn, string restricted)
    {
        await using var context = await NewContextAsync(device);

        var cut = context.Render<MauiLogin>();

        cut.Find(".login-subtitle").TextContent.Should().Be(subtitle);
        cut.Find(".login-btn").TextContent.Trim().Should().Be(signIn);
        cut.Find(".login-footer").TextContent.Should().Contain(restricted);
    }

    [Theory]
    [InlineData("en-US", "Sign-in is not configured in this installation: ")]
    [InlineData("pt-BR", "O login não está configurado nesta instalação: ")]
    public async Task ANotConfiguredSignIn_IsReportedInTheDevicesLanguage_WithTheSettingsOwnText(string device, string prefix)
    {
        await using var context = await NewContextAsync(device);
        var cut = context.Render<MauiLogin>();

        await cut.Find(".login-btn").ClickAsync(new Microsoft.AspNetCore.Components.Web.MouseEventArgs());

        cut.WaitForAssertion(() => cut.Find(".login-error").TextContent.Should().Contain(prefix + NotConfigured));
    }

    public static TheoryData<string, string> SignInKeys()
    {
        string[] keys =
        [
            "login.subtitle", "login.description", "login.signIn", "login.signingIn", "login.restricted",
            "login.contactAdmin", "login.error.notConfigured", "login.error.failed", "app.authorizing", "app.notFound",
        ];
        var data = new TheoryData<string, string>();
        foreach (var device in new[] { "es-AR", "en-US", "pt-BR" })
        {
            foreach (var key in keys)
            {
                data.Add(device, key);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SignInKeys))]
    public async Task EveryKeyOfTheSignInExperience_IsTranslated(string device, string key)
    {
        await using var context = await NewContextAsync(device);

        var text = context.Services.GetRequiredService<IJsonStringLocalizer>()[key];

        text.Should().NotBeNullOrWhiteSpace().And.NotBe(key);
    }

    [Fact]
    public void TheRoutersOwnTexts_ComeFromTheLocalizer()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
        {
            directory = directory.Parent;
        }

        var markup = File.ReadAllText(Path.Combine(directory!.FullName, "apps", "GeoAssets.MAUI", "WebApp.razor"));

        markup.Should().Contain("@L[\"app.authorizing\"]").And.Contain("@L[\"app.notFound\"]");
        markup.Should().NotContain("Verificando autenticación").And.NotContain("Página no encontrada");
    }

    private static async Task<BunitContext> NewContextAsync(string device)
    {
        var context = new BunitContext();
        context.Services.Configure<LocalizationOptions>(opts =>
        {
            opts.DefaultCulture = "es";
            opts.SupportedCultures = ["es", "en", "pt"];
        });
        context.Services.AddSingleton<ICulturePreferenceStore, NoChoice>();
        context.Services.AddSingleton(sp => new DeviceCultureService(
            sp.GetRequiredService<IOptions<LocalizationOptions>>(), sp.GetRequiredService<ICulturePreferenceStore>(), () => new CultureInfo(device)));
        context.Services.AddSingleton<ICultureService>(sp => sp.GetRequiredService<DeviceCultureService>());
        context.Services.AddSingleton<IJsonStringLocalizer, EmbeddedJsonStringLocalizer>();
        context.Services.AddSingleton(new MauiMsalAuthenticationStateProvider(
            MauiMsalClient.Unconfigured(NotConfigured),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["GeoAssetsServer:BaseUrl"] = BaseUrl.ToString(),
                ["GeoAssetsServer:ApiScope"] = Scope,
            }).Build(),
            new ApiScopeRoutes(BaseUrl, Scope)));

        context.Services.GetRequiredService<IJsonStringLocalizer>();
        await context.Services.GetRequiredService<DeviceCultureService>().InitAsync();
        return context;
    }
}
