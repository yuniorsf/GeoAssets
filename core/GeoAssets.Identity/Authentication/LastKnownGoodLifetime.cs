using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace GeoAssets.Identity.Authentication;

/// <summary>
/// How long a bearer-validating host keeps honouring a signing key after the provider's refreshed metadata no longer
/// publishes it (XD01-544): <c>{section}:LastKnownGoodLifetime</c> (e.g. <c>AzureAdCiam:LastKnownGoodLifetime</c>), a
/// positive <see cref="TimeSpan"/>, default <see cref="Default"/> (5 minutes). The kernel and the vertical hosts give it to
/// their JwtBearer configuration manager as IdentityModel's last-known-good lifetime (IdentityModel's own default is one
/// hour): a configuration that validated a token stays usable for that long after it was last the current one, so a brief
/// bad or partial metadata publication does not lock callers out, while a key retired from the JWKS stops validating within
/// the lifetime. The gateway's token validator keeps no last-known-good configuration and refuses a retired key at once.
/// </summary>
public static class LastKnownGoodLifetime
{
    /// <summary>The key, relative to the identity section: <c>LastKnownGoodLifetime</c>.</summary>
    public const string ConfigurationKey = "LastKnownGoodLifetime";

    /// <summary>The lifetime when the key is absent or blank: 5 minutes.</summary>
    public static readonly TimeSpan Default = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Reads <c>LastKnownGoodLifetime</c> from <paramref name="section"/>: <see cref="Default"/> when absent or blank, else
    /// the value as an invariant <see cref="TimeSpan"/> (<c>hh:mm:ss</c>). Throws <see cref="InvalidOperationException"/>
    /// when the value is not a time span or is not positive, so a host fails at startup rather than running with no grace
    /// or an unintended one.
    /// </summary>
    public static TimeSpan Resolve(IConfigurationSection section)
    {
        ArgumentNullException.ThrowIfNull(section);

        var raw = section[ConfigurationKey];
        if (string.IsNullOrWhiteSpace(raw))
            return Default;

        if (!TimeSpan.TryParse(raw.Trim(), CultureInfo.InvariantCulture, out var lifetime) || lifetime <= TimeSpan.Zero)
        {
            throw new InvalidOperationException(
                $"'{ConfigurationPath.Combine(section.Path, ConfigurationKey)}' must be a positive time span such as 00:05:00; it is '{raw}'.");
        }

        return lifetime;
    }
}
