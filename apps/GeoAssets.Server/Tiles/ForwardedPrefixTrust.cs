using System.Net;
using IPNetwork = System.Net.IPNetwork;

namespace GeoAssets.Server.Tiles;

/// <summary>
/// Whose <c>X-Forwarded-Prefix</c> <c>style.json</c> believes (XD01-483): the gateway's silo path routes
/// (<c>/silos/{tenantDomain}/tiles/**</c>) send it so a silo's tile URLs stay under its prefix, and it is honoured only
/// when the request's immediate peer is one of <c>GeoAssets:ForwardedPrefix:TrustedProxies</c> (IP addresses) or inside
/// one of <c>GeoAssets:ForwardedPrefix:TrustedNetworks</c> (CIDR) — the gateway's own <c>X-Forwarded-For</c> trust model.
/// None by default, and then every prefix is ignored: the style is exactly what it is without one. A blank entry is
/// skipped; an unknown key or a value that is not an address or a network fails the startup.
/// </summary>
public sealed class ForwardedPrefixTrust
{
    /// <summary>The configuration section.</summary>
    public const string SectionKey = "GeoAssets:ForwardedPrefix";

    private const string ProxiesKey = "TrustedProxies";

    private const string NetworksKey = "TrustedNetworks";

    private readonly IReadOnlyList<IPAddress> _proxies;

    private readonly IReadOnlyList<IPNetwork> _networks;

    public ForwardedPrefixTrust(IEnumerable<IPAddress> proxies, IEnumerable<IPNetwork> networks)
    {
        ArgumentNullException.ThrowIfNull(proxies);
        ArgumentNullException.ThrowIfNull(networks);

        _proxies = [.. proxies.Select(Normalized)];
        _networks = [.. networks];
    }

    /// <summary>No peer is trusted: every <c>X-Forwarded-Prefix</c> is ignored.</summary>
    public static ForwardedPrefixTrust None { get; } = new([], []);

    /// <summary>Whether no proxy and no network is trusted.</summary>
    public bool IsEmpty => _proxies.Count == 0 && _networks.Count == 0;

    /// <summary>The trust of <paramref name="configuration"/>'s <see cref="SectionKey"/> section (<see cref="None"/> without one).</summary>
    /// <exception cref="InvalidOperationException">A key is unknown, or a value is not an IP address (proxies) or a CIDR network (networks).</exception>
    public static ForwardedPrefixTrust From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(SectionKey);
        foreach (var child in section.GetChildren())
        {
            if (!string.Equals(child.Key, ProxiesKey, StringComparison.OrdinalIgnoreCase) && !string.Equals(child.Key, NetworksKey, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"'{child.Path}' is not a setting of '{section.Path}'; its settings are {ProxiesKey}, {NetworksKey}.");
        }

        var proxies = Values(section.GetSection(ProxiesKey))
            .Select(value => IPAddress.TryParse(value.Value, out var address)
                ? address
                : throw new InvalidOperationException($"'{value.Path}' must be an IP address; it is '{value.Value}'."))
            .ToList();
        var networks = Values(section.GetSection(NetworksKey))
            .Select(value => IPNetwork.TryParse(value.Value, out var network)
                ? network
                : throw new InvalidOperationException($"'{value.Path}' must be a CIDR network (e.g. 172.16.0.0/12); it is '{value.Value}'."))
            .ToList();

        return proxies.Count == 0 && networks.Count == 0 ? None : new ForwardedPrefixTrust(proxies, networks);
    }

    /// <summary>Whether <paramref name="peer"/> (the connection's remote address; <c>null</c> = unknown, never trusted) may name a prefix.</summary>
    public bool Trusts(IPAddress? peer)
    {
        if (peer is null || IsEmpty) return false;

        var address = Normalized(peer);
        return _proxies.Contains(address) || _networks.Any(network => network.Contains(address));
    }

    private static IPAddress Normalized(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    /// <summary>The non-blank values of <paramref name="list"/>, a list section or a single value.</summary>
    private static IEnumerable<(string Path, string Value)> Values(IConfigurationSection list)
    {
        var entries = list.Value is null ? list.GetChildren() : [list];
        foreach (var entry in entries)
        {
            if (entry.GetChildren().Any())
                throw new InvalidOperationException($"'{entry.Path}' must be a value, not a section.");
            if (entry.Value?.Trim() is { Length: > 0 } value)
                yield return (entry.Path, value);
        }
    }
}
