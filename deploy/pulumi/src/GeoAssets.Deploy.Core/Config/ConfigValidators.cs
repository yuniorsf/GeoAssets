using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace GeoAssets.Deploy.Core.Config;

/// <summary>
/// Pure validation and IPv4 CIDR calculation helpers matching the invariants enforced across GeoAssets environments.
/// </summary>
public static partial class ConfigValidators
{
    private static readonly HashSet<string> ReservedSiloNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "shared",
        "tls",
        "system",
        "kernel",
        "gateway",
        "web"
    };

    [GeneratedRegex("^[a-z0-9]{2,10}$", RegexOptions.CultureInvariant)]
    private static partial Regex SiloNameRegex();

    [GeneratedRegex("^v[0-9A-Za-z][0-9A-Za-z._-]{0,126}$", RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseTagRegex();

    [GeneratedRegex("^sha256:[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256DigestRegex();

    /// <summary>
    /// Validates that every CIDR is a well-formed IPv4 prefix with prefix length >= 8 (rejecting 0.0.0.0/0 and overly broad ranges).
    /// </summary>
    public static void ValidateCidrs(IEnumerable<string> cidrs, string parameterName, bool allowEmpty = false)
    {
        ArgumentNullException.ThrowIfNull(cidrs);
        var list = cidrs.ToList();
        if (!allowEmpty && list.Count == 0)
        {
            throw new ArgumentException($"{parameterName} must contain at least one IPv4 CIDR.", parameterName);
        }

        foreach (var cidr in list)
        {
            var (_, prefixLength) = ParseIpv4Cidr(cidr, parameterName);
            if (prefixLength < 8 || prefixLength > 32)
            {
                throw new ArgumentException(
                    $"{parameterName} contains '{cidr}': prefix length must be between /8 and /32.",
                    parameterName);
            }
        }
    }

    public static void ValidateNonEmptyIds(IEnumerable<string> ids, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var list = ids.Where(static id => !string.IsNullOrWhiteSpace(id)).ToList();
        if (list.Count == 0)
        {
            throw new ArgumentException($"{parameterName} must contain at least one Entra object ID.", parameterName);
        }
    }

    public static void ValidateSiloName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !SiloNameRegex().IsMatch(name))
        {
            throw new ArgumentException(
                $"Silo name '{name}' must be 2 to 10 lowercase alphanumeric characters.",
                nameof(name));
        }

        if (ReservedSiloNames.Contains(name))
        {
            throw new ArgumentException(
                $"Silo name '{name}' is reserved and cannot be used.",
                nameof(name));
        }
    }

    public static void ValidateReleaseTag(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag) || !ReleaseTagRegex().IsMatch(tag))
        {
            throw new ArgumentException(
                $"Release tag '{tag}' must match ^v[0-9A-Za-z][0-9A-Za-z._-]{{0,126}}$.",
                nameof(tag));
        }
    }

    public static void ValidateDigest(string digest, string imageName)
    {
        if (string.IsNullOrWhiteSpace(digest) || !Sha256DigestRegex().IsMatch(digest))
        {
            throw new ArgumentException(
                $"Image '{imageName}' digest '{digest}' must be a valid sha256:<64 hex chars> digest.",
                nameof(digest));
        }
    }

    /// <summary>
    /// Equivalent to Terraform's cidrsubnet(prefix, newbits, netnum) for IPv4 CIDRs.
    /// </summary>
    public static string CidrSubnet(string baseCidr, int newBits, uint netNum)
    {
        var (network, prefixLength) = ParseIpv4Cidr(baseCidr, nameof(baseCidr));
        var targetPrefix = prefixLength + newBits;
        if (newBits < 0 || targetPrefix > 32)
        {
            throw new ArgumentOutOfRangeException(nameof(newBits), "Resulting prefix length must be between 0 and 32.");
        }

        var maxNetNum = newBits == 32 ? uint.MaxValue : (1UL << newBits) - 1;
        if (netNum > maxNetNum)
        {
            throw new ArgumentOutOfRangeException(nameof(netNum), $"netnum {netNum} exceeds capacity for {newBits} new bits.");
        }

        var shifted = netNum << (32 - targetPrefix);
        var subnetAddress = network | shifted;
        return $"{UintToIpv4(subnetAddress)}/{targetPrefix}";
    }

    /// <summary>
    /// Equivalent to Terraform's cidrhost(prefix, hostnum) for IPv4 CIDRs.
    /// </summary>
    public static string CidrHost(string cidr, uint hostNum)
    {
        var (network, prefixLength) = ParseIpv4Cidr(cidr, nameof(cidr));
        var hostBits = 32 - prefixLength;
        var maxHosts = hostBits == 32 ? uint.MaxValue : (1UL << hostBits) - 1;
        if (hostNum > maxHosts)
        {
            throw new ArgumentOutOfRangeException(nameof(hostNum), $"Host number {hostNum} is outside {cidr}.");
        }

        return UintToIpv4(network + hostNum);
    }

    private static (uint Network, int PrefixLength) ParseIpv4Cidr(string cidr, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(cidr))
        {
            throw new ArgumentException($"{parameterName} contains an empty CIDR.", parameterName);
        }

        var parts = cidr.Split('/');
        if (parts.Length != 2
            || !IPAddress.TryParse(parts[0], out var ip)
            || ip.AddressFamily != AddressFamily.InterNetwork
            || !int.TryParse(parts[1], out var prefixLength)
            || prefixLength < 0
            || prefixLength > 32)
        {
            throw new ArgumentException($"{parameterName} contains an invalid IPv4 CIDR: '{cidr}'.", parameterName);
        }

        var raw = BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
        var mask = prefixLength == 0 ? 0u : uint.MaxValue << (32 - prefixLength);
        return (raw & mask, prefixLength);
    }

    private static string UintToIpv4(uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return new IPAddress(bytes).ToString();
    }
}
