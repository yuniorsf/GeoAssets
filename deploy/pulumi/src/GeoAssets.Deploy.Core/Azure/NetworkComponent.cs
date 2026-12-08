using GeoAssets.Deploy.Core.Config;
using Pulumi;
using Network = Pulumi.AzureNative.Network;
using PrivateDns = Pulumi.AzureNative.PrivateDns;

namespace GeoAssets.Deploy.Core.Azure;

public sealed record NetworkComponentArgs(
    string BaseName,
    string Location,
    Input<string> ResourceGroupName,
    string AddressSpace,
    IReadOnlyDictionary<string, string> Tags);

public sealed class NetworkComponent : ComponentResource
{
    public Output<string> VirtualNetworkId { get; }
    public Output<string> AksSubnetId { get; }
    public string AksSubnetCidr { get; }
    public Output<string> PostgresSubnetId { get; }
    public string PostgresSubnetCidr { get; }
    public Output<string> AppGatewaySubnetId { get; }
    public Output<string> PrivateEndpointsSubnetId { get; }
    public Output<string> PostgresPrivateDnsZoneId { get; }
    public Output<string> KeyVaultPrivateDnsZoneId { get; }

    public NetworkComponent(string name, NetworkComponentArgs args, ComponentResourceOptions? options = null)
        : base("geoassets:azure:Network", name, options)
    {
        ArgumentNullException.ThrowIfNull(args);
        ConfigValidators.ValidateCidrs([args.AddressSpace], nameof(args.AddressSpace));

        AksSubnetCidr = ConfigValidators.CidrSubnet(args.AddressSpace, 6, 0);
        PostgresSubnetCidr = ConfigValidators.CidrSubnet(args.AddressSpace, 8, 4);
        var appGatewaySubnetCidr = ConfigValidators.CidrSubnet(args.AddressSpace, 8, 5);
        var privateEndpointsSubnetCidr = ConfigValidators.CidrSubnet(args.AddressSpace, 8, 6);

        var childOpts = new CustomResourceOptions { Parent = this };

        var vnet = new Network.VirtualNetwork($"{name}-vnet", new Network.VirtualNetworkArgs
        {
            VirtualNetworkName = $"vnet-{args.BaseName}",
            Location = args.Location,
            ResourceGroupName = args.ResourceGroupName,
            AddressSpace = new Network.Inputs.AddressSpaceArgs
            {
                AddressPrefixes = { args.AddressSpace }
            },
            Tags = ToInputMap(args.Tags)
        }, childOpts);

        var aksSubnet = new Network.Subnet($"{name}-snet-aks", new Network.SubnetArgs
        {
            SubnetName = "snet-aks",
            ResourceGroupName = args.ResourceGroupName,
            VirtualNetworkName = vnet.Name,
            AddressPrefix = AksSubnetCidr
        }, childOpts);

        var postgresSubnet = new Network.Subnet($"{name}-snet-postgres", new Network.SubnetArgs
        {
            SubnetName = "snet-postgres",
            ResourceGroupName = args.ResourceGroupName,
            VirtualNetworkName = vnet.Name,
            AddressPrefix = PostgresSubnetCidr,
            Delegations =
            {
                new Network.Inputs.DelegationArgs
                {
                    Name = "postgres-flexible-server",
                    ServiceName = "Microsoft.DBforPostgreSQL/flexibleServers"
                }
            }
        }, new CustomResourceOptions { Parent = this, DependsOn = { aksSubnet } });

        var appGatewaySubnet = new Network.Subnet($"{name}-snet-appgw", new Network.SubnetArgs
        {
            SubnetName = "snet-app-gateway",
            ResourceGroupName = args.ResourceGroupName,
            VirtualNetworkName = vnet.Name,
            AddressPrefix = appGatewaySubnetCidr
        }, new CustomResourceOptions { Parent = this, DependsOn = { postgresSubnet } });

        var privateEndpointsSubnet = new Network.Subnet($"{name}-snet-pe", new Network.SubnetArgs
        {
            SubnetName = "snet-private-endpoints",
            ResourceGroupName = args.ResourceGroupName,
            VirtualNetworkName = vnet.Name,
            AddressPrefix = privateEndpointsSubnetCidr
        }, new CustomResourceOptions { Parent = this, DependsOn = { appGatewaySubnet } });

        var postgresDnsZone = new PrivateDns.PrivateZone($"{name}-dns-pg", new PrivateDns.PrivateZoneArgs
        {
            PrivateZoneName = $"{args.BaseName}.private.postgres.database.azure.com",
            ResourceGroupName = args.ResourceGroupName,
            Location = "global",
            Tags = ToInputMap(args.Tags)
        }, childOpts);

        _ = new PrivateDns.VirtualNetworkLink($"{name}-dnslink-pg", new PrivateDns.VirtualNetworkLinkArgs
        {
            VirtualNetworkLinkName = $"link-{args.BaseName}-postgres",
            ResourceGroupName = args.ResourceGroupName,
            PrivateZoneName = postgresDnsZone.Name,
            Location = "global",
            RegistrationEnabled = false,
            VirtualNetwork = new PrivateDns.Inputs.SubResourceArgs { Id = vnet.Id },
            Tags = ToInputMap(args.Tags)
        }, childOpts);

        var keyVaultDnsZone = new PrivateDns.PrivateZone($"{name}-dns-kv", new PrivateDns.PrivateZoneArgs
        {
            PrivateZoneName = "privatelink.vaultcore.azure.net",
            ResourceGroupName = args.ResourceGroupName,
            Location = "global",
            Tags = ToInputMap(args.Tags)
        }, childOpts);

        _ = new PrivateDns.VirtualNetworkLink($"{name}-dnslink-kv", new PrivateDns.VirtualNetworkLinkArgs
        {
            VirtualNetworkLinkName = $"link-{args.BaseName}-key-vault",
            ResourceGroupName = args.ResourceGroupName,
            PrivateZoneName = keyVaultDnsZone.Name,
            Location = "global",
            RegistrationEnabled = false,
            VirtualNetwork = new PrivateDns.Inputs.SubResourceArgs { Id = vnet.Id },
            Tags = ToInputMap(args.Tags)
        }, childOpts);

        VirtualNetworkId = vnet.Id;
        AksSubnetId = aksSubnet.Id;
        PostgresSubnetId = postgresSubnet.Id;
        AppGatewaySubnetId = appGatewaySubnet.Id;
        PrivateEndpointsSubnetId = privateEndpointsSubnet.Id;
        PostgresPrivateDnsZoneId = postgresDnsZone.Id;
        KeyVaultPrivateDnsZoneId = keyVaultDnsZone.Id;

        RegisterOutputs(new Dictionary<string, object?>
        {
            ["virtualNetworkId"] = VirtualNetworkId,
            ["aksSubnetId"] = AksSubnetId,
            ["aksSubnetCidr"] = AksSubnetCidr,
            ["postgresSubnetId"] = PostgresSubnetId,
            ["appGatewaySubnetId"] = AppGatewaySubnetId,
            ["privateEndpointsSubnetId"] = PrivateEndpointsSubnetId,
            ["postgresPrivateDnsZoneId"] = PostgresPrivateDnsZoneId,
            ["keyVaultPrivateDnsZoneId"] = KeyVaultPrivateDnsZoneId
        });
    }

    public static InputMap<string> ToInputMap(IReadOnlyDictionary<string, string> tags)
    {
        var map = new InputMap<string>();
        foreach (var (key, value) in tags)
        {
            map[key] = value;
        }

        return map;
    }
}
