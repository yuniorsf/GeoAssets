namespace GeoAssets.Web;

public partial class App
{
    protected override async Task OnInitializedAsync()
    {
        // Resolve culture from localStorage / browser and load the first JSON file
        // before any component renders so there is no flash of untranslated keys.
        await CultureService.InitAsync();
        await Localizer.LoadAsync(CultureService.CurrentCulture);

        // Syncs C# state (topbar active-button display) to whatever the inline script in
        // index.html already applied to data-bs-theme before first paint — see
        // BlazorThemeService's doc comment for why the flash is actually prevented there,
        // not here.
        await ThemeService.InitAsync();

        // Loads the persisted autosave on/off + interval preference and starts the background
        // tick loop (XD01-143) — a no-op until a Project is actually opened (XD01-145/146).
        await AutosaveService.InitAsync();

        // The server's order types, if the startup load had no token yet (a session that starts from the sign-in redirect):
        // loaded as soon as the user is signed in, through the AuthenticationStateProvider the components see (XD01-516).
        OrderTypeLoader.LoadOnSignIn(AuthenticationStateProvider);
    }
}
