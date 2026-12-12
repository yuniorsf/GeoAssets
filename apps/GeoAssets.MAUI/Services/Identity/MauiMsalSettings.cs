using Microsoft.Extensions.Configuration;

namespace GeoAssets.MAUI.Services.Identity;

/// <summary>
/// The MAUI app's MSAL.NET settings (XD01-573): the <c>AzureAdCiamMaui</c> section, validated, and the one redirect URI
/// the mobile platforms use, <c>msauth.{ApplicationId}://auth</c>. That scheme is the one Platforms/iOS and
/// Platforms/MacCatalyst's Info.plist and Platforms/Android/AndroidManifest.xml declare and the CIAM registration lists.
/// It is set explicitly because MSAL's default there is <c>msal{ClientId}://auth</c>, which would need the client id in
/// the platform files of a public repository.
/// <para>
/// <see cref="InstanceDiscovery"/> (<c>AzureAdCiamMaui:InstanceDiscovery</c>, default <see langword="true"/>) is turned
/// off only for an authority that is not Microsoft's — the E2E stack's test identity provider (XD01-656), which MSAL's
/// instance discovery would otherwise reject as an unknown host.
/// </para>
/// </summary>
internal sealed record MauiMsalSettings(string ClientId, Uri Authority, string RedirectUri, bool InstanceDiscovery = true)
{
    public const string SectionName = "AzureAdCiamMaui";
    public const string ClientIdKey = SectionName + ":ClientId";
    public const string AuthorityKey = SectionName + ":Authority";
    public const string InstanceDiscoveryKey = SectionName + ":InstanceDiscovery";

    // appsettings.json ships "YOUR_…" placeholders; a value still holding one is treated as unset.
    private const string PlaceholderMarker = "YOUR_";

    /// <summary>The redirect URI for an app whose bundle id (iOS/Mac Catalyst) or package name (Android) is <paramref name="applicationId"/>.</summary>
    public static string RedirectUriFor(string applicationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);
        return $"msauth.{applicationId}://auth";
    }

    /// <summary>Reads and validates the section; never throws for a missing, placeholder or malformed value.</summary>
    public static MauiMsalSettingsResult Read(IConfiguration configuration, string applicationId)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationId);

        var problems = new List<string>();

        var clientId = configuration[ClientIdKey]?.Trim();
        if (string.IsNullOrEmpty(clientId) || IsPlaceholder(clientId))
            problems.Add($"{ClientIdKey} is not set.");
        else if (!Guid.TryParse(clientId, out _))
            problems.Add($"{ClientIdKey} must be the app registration's application (client) id, a GUID.");

        var authorityText = configuration[AuthorityKey]?.Trim();
        Uri? authority = null;
        if (string.IsNullOrEmpty(authorityText) || IsPlaceholder(authorityText))
            problems.Add($"{AuthorityKey} is not set.");
        else if (!Uri.TryCreate(authorityText, UriKind.Absolute, out authority) || !string.Equals(authority.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
            problems.Add($"{AuthorityKey} must be an absolute https URL.");

        var instanceDiscoveryText = configuration[InstanceDiscoveryKey]?.Trim();
        var instanceDiscovery = true;
        if (!string.IsNullOrEmpty(instanceDiscoveryText) && !bool.TryParse(instanceDiscoveryText, out instanceDiscovery))
            problems.Add($"{InstanceDiscoveryKey}, when set, must be true or false.");

        return problems.Count == 0
            ? MauiMsalSettingsResult.Valid(new MauiMsalSettings(clientId!, authority!, RedirectUriFor(applicationId), instanceDiscovery))
            : MauiMsalSettingsResult.Invalid(string.Join(" ", problems));
    }

    private static bool IsPlaceholder(string value) => value.Contains(PlaceholderMarker, StringComparison.Ordinal);
}
