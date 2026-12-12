using System.Reflection;
using Microsoft.Extensions.Configuration;

namespace GeoAssets.MAUI.Extensions;

/// <summary>
/// The app's settings, read from JSON files embedded into its assembly: <c>appsettings.json</c>, then the optional,
/// git-ignored <c>appsettings.Local.json</c> over it (XD01-403) — the real CIAM authority, client id and route scopes
/// of a developer's run, which stay out of the public repository (see <c>appsettings.Local.json.example</c>) — then,
/// only in a build that names one (<c>-p:GeoAssetsSettingsProfile=E2E</c>, XD01-656), a committed profile over both.
/// </summary>
internal static class MauiEmbeddedSettings
{
    public const string AppSettingsResourceName = "GeoAssets.MAUI.appsettings.json";

    public const string LocalAppSettingsResourceName = "GeoAssets.MAUI.appsettings.Local.json";

    public const string ProfileAppSettingsResourceName = "GeoAssets.MAUI.appsettings.Profile.json";

    /// <summary>
    /// Adds each named JSON resource of <paramref name="assembly"/> that exists, in order — a later one overrides an
    /// earlier one's keys — and skips a missing one. The contents are copied, so the builder may be built later.
    /// </summary>
    public static IConfigurationBuilder AddEmbeddedJsonResources(
        this IConfigurationBuilder builder, Assembly assembly, params string[] resourceNames)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(resourceNames);

        foreach (var resourceName in resourceNames)
        {
            using var resource = assembly.GetManifestResourceStream(resourceName);
            if (resource is null)
                continue;

            var contents = new MemoryStream();
            resource.CopyTo(contents);
            contents.Position = 0;
            builder.AddJsonStream(contents);
        }

        return builder;
    }
}
