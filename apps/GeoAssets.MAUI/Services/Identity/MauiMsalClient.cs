using Microsoft.Identity.Client;

namespace GeoAssets.MAUI.Services.Identity;

/// <summary>
/// The app's MSAL.NET public client, or the reason there is none (XD01-573). Missing or placeholder
/// <c>AzureAdCiamMaui</c> settings used to make building <see cref="IPublicClientApplication"/> throw the first time a
/// <c>GeoAssetsServer</c> client was created, closing the app at start-up. Now <see cref="Application"/> is
/// <see langword="null"/>: requests go out without a token, the user is signed out, and signing in throws
/// <see cref="MauiAuthenticationNotConfiguredException"/> naming the setting at fault.
/// </summary>
internal sealed class MauiMsalClient
{
    private MauiMsalClient(IPublicClientApplication? application, string? configurationProblem)
    {
        Application = application;
        ConfigurationProblem = configurationProblem;
    }

    /// <summary>The public client, or <see langword="null"/> when the settings are missing or invalid.</summary>
    public IPublicClientApplication? Application { get; }

    /// <summary>Why <see cref="Application"/> is <see langword="null"/>; <see langword="null"/> when it isn't.</summary>
    public string? ConfigurationProblem { get; }

    /// <summary>
    /// Builds the public client from <paramref name="settings"/> with its explicit redirect URI, unless
    /// <paramref name="useDefaultRedirectUri"/> (Windows, whose MSAL default is not a custom scheme). A failure to build
    /// it becomes a configuration problem instead of an exception.
    /// </summary>
    public static MauiMsalClient Create(
        MauiMsalSettingsResult settings,
        bool useDefaultRedirectUri = false,
        Func<PublicClientApplicationBuilder, PublicClientApplicationBuilder>? configurePlatform = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Settings is not { } valid)
            return Unconfigured(settings.Problem ?? "The authentication settings are missing.");

        try
        {
            var builder = PublicClientApplicationBuilder
                .Create(valid.ClientId)
                .WithAuthority(valid.Authority);
            if (!valid.InstanceDiscovery)
                builder = builder.WithInstanceDiscovery(false);
            builder = useDefaultRedirectUri ? builder.WithDefaultRedirectUri() : builder.WithRedirectUri(valid.RedirectUri);
            if (configurePlatform is not null)
                builder = configurePlatform(builder);
            return new MauiMsalClient(builder.Build(), null);
        }
        catch (Exception ex) when (ex is MsalException or ArgumentException or InvalidOperationException)
        {
            return Unconfigured($"The authentication settings were rejected: {ex.Message}");
        }
    }

    /// <summary>A client with no public client application, for <paramref name="problem"/>.</summary>
    public static MauiMsalClient Unconfigured(string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(problem);
        return new MauiMsalClient(null, problem);
    }

    /// <summary>The public client; throws <see cref="MauiAuthenticationNotConfiguredException"/> when there is none.</summary>
    public IPublicClientApplication GetRequiredApplication() =>
        Application ?? throw new MauiAuthenticationNotConfiguredException(ConfigurationProblem!);
}
