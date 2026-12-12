using System.Globalization;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Shared.Localization;
using GeoAssets.Web.Pages;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace GeoAssets.Web.Tests.Identity;

/// <summary>
/// XD01-665: the Web's sign-in page, its authentication states and the router's own texts read the localizer (the
/// <c>login.*</c> and <c>app.*</c> keys MAUI's sign-in page uses, XD01-664) — they were always Spanish.
/// </summary>
public sealed class WebLoginLocalizationTests : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;
    private readonly CultureInfo _uiCulture = CultureInfo.CurrentUICulture;

    private sealed class Chosen(string culture) : ICulturePreferenceStore
    {
        public string? Get() => culture;

        public void Set(string cultureName) { }
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        CultureInfo.CurrentUICulture = _uiCulture;
    }

    [Theory]
    [InlineData("en", "Geospatial asset management", "Sign in with Microsoft", "Access is restricted to authorized users.")]
    [InlineData("es", "Gestión de activos geoespaciales", "Ingresar con Microsoft", "El acceso está restringido a usuarios autorizados.")]
    [InlineData("pt", "Gestão de ativos geoespaciais", "Entrar com a Microsoft", "O acesso é restrito a usuários autorizados.")]
    public async Task TheSignInPage_IsInTheChosenLanguage(string language, string subtitle, string signIn, string restricted)
    {
        await using var context = await NewContextAsync(language);

        var cut = context.Render<Login>();

        cut.Find(".login-subtitle").TextContent.Should().Be(subtitle);
        cut.Find(".login-btn").TextContent.Trim().Should().Be(signIn);
        cut.Find(".login-footer").TextContent.Should().Contain(restricted);
    }

    public static TheoryData<string, string> Keys()
    {
        string[] keys =
        [
            "login.subtitle", "login.description", "login.signIn", "login.signingIn", "login.restricted",
            "login.contactAdmin", "login.error.failed", "login.completing", "login.signingOut", "login.signedOut",
            "login.signedOutPrompt", "login.signInAgain", "app.authorizing", "app.notFound",
        ];
        var data = new TheoryData<string, string>();
        foreach (var language in new[] { "es", "en", "pt" })
        {
            foreach (var key in keys)
            {
                data.Add(language, key);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public async Task EveryKeyOfTheSignInExperience_IsTranslated(string language, string key)
    {
        await using var context = await NewContextAsync(language);

        var text = context.Services.GetRequiredService<IJsonStringLocalizer>()[key];

        text.Should().NotBeNullOrWhiteSpace().And.NotBe(key);
    }

    [Theory]
    [InlineData("App.razor")]
    [InlineData("Pages/Authentication.razor")]
    [InlineData("Pages/Login.razor")]
    public void TheMarkup_HoldsNoSpanishText(string file)
    {
        var markup = File.ReadAllText(Path.Combine(WebDirectory(), file));

        string[] spanish =
        [
            "Verificando", "Página no encontrada", "Iniciando sesión", "Cerrando sesión", "Sesión cerrada",
            "Ha cerrado sesión", "Iniciar sesión", "Gestión de activos", "Ingresar con", "El acceso está",
        ];
        foreach (var text in spanish)
        {
            markup.Should().NotContain(text);
        }
    }

    private static string WebDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the tests run inside the repository");
        return Path.Combine(directory!.FullName, "apps", "GeoAssets.Web");
    }

    private static async Task<BunitContext> NewContextAsync(string language)
    {
        var context = new BunitContext();
        context.AddAuthorization();
        context.Services.Configure<LocalizationOptions>(opts =>
        {
            opts.DefaultCulture = "es";
            opts.SupportedCultures = ["es", "en", "pt"];
        });
        context.Services.AddSingleton<ICulturePreferenceStore>(new Chosen(language));
        context.Services.AddSingleton(sp => new DeviceCultureService(
            sp.GetRequiredService<IOptions<LocalizationOptions>>(), sp.GetRequiredService<ICulturePreferenceStore>(), () => CultureInfo.InvariantCulture));
        context.Services.AddSingleton<ICultureService>(sp => sp.GetRequiredService<DeviceCultureService>());
        context.Services.AddSingleton<IJsonStringLocalizer, EmbeddedJsonStringLocalizer>();

        context.Services.GetRequiredService<IJsonStringLocalizer>();
        await context.Services.GetRequiredService<DeviceCultureService>().InitAsync();
        return context;
    }
}
