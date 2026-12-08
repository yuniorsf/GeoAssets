using GeoAssets.Deploy.Core.Config;
using Pulumi;
using Auth = Pulumi.AzureNative.Authorization;
using KeyVault = Pulumi.AzureNative.KeyVault;
using Monitor = Pulumi.AzureNative.Monitor;
using Network = Pulumi.AzureNative.Network;

namespace GeoAssets.Deploy.Core.Azure;

public sealed record KeyVaultComponentArgs(
    string VaultName,
    string Location,
    Input<string> ResourceGroupName,
    string SubscriptionId,
    string TenantId,
    Input<string> PrivateEndpointSubnetId,
    Input<string> PrivateDnsZoneId,
    IReadOnlyList<string> DeployerIpRanges,
    IReadOnlyList<string> OfficerObjectIds,
    string OfficerRoleGuid,
    Input<string> LogAnalyticsWorkspaceId,
    IReadOnlyDictionary<string, string> Tags);

public sealed class KeyVaultComponent : ComponentResource
{
    public Output<string> VaultId { get; }
    public Output<string> VaultName { get; }
    public Output<string> VaultUri { get; }

    public KeyVaultComponent(string name, KeyVaultComponentArgs args, ComponentResourceOptions? options = null)
        : base("geoassets:azure:KeyVault", name, options)
    {
        ArgumentNullException.ThrowIfNull(args);
        ConfigValidators.ValidateCidrs(args.DeployerIpRanges, nameof(args.DeployerIpRanges), allowEmpty: true);
        ConfigValidators.ValidateNonEmptyIds(args.OfficerObjectIds, nameof(args.OfficerObjectIds));

        var ipRules = new InputList<KeyVault.Inputs.IPRuleArgs>();
        foreach (var cidr in args.DeployerIpRanges)
        {
            ipRules.Add(new KeyVault.Inputs.IPRuleArgs { Value = cidr });
        }

        var vault = new KeyVault.Vault($"{name}-kv", new KeyVault.VaultArgs
        {
            VaultName = args.VaultName,
            Location = args.Location,
            ResourceGroupName = args.ResourceGroupName,
            Properties = new KeyVault.Inputs.VaultPropertiesArgs
            {
                TenantId = args.TenantId,
                Sku = new KeyVault.Inputs.SkuArgs
                {
                    Family = KeyVault.SkuFamily.A,
                    Name = KeyVault.SkuName.Standard
                },
                EnableRbacAuthorization = true,
                EnablePurgeProtection = true,
                EnableSoftDelete = true,
                SoftDeleteRetentionInDays = 90,
                PublicNetworkAccess = args.DeployerIpRanges.Count > 0 ? "Enabled" : "Disabled",
                NetworkAcls = new KeyVault.Inputs.NetworkRuleSetArgs
                {
                    DefaultAction = KeyVault.NetworkRuleAction.Deny,
                    Bypass = KeyVault.NetworkRuleBypassOptions.None,
                    IpRules = ipRules
                }
            },
            Tags = NetworkComponent.ToInputMap(args.Tags)
        }, new CustomResourceOptions
        {
            Parent = this,
            Protect = true
        });

        var privateEndpoint = new Network.PrivateEndpoint($"{name}-pe", new Network.PrivateEndpointArgs
        {
            PrivateEndpointName = $"pe-{args.VaultName}",
            Location = args.Location,
            ResourceGroupName = args.ResourceGroupName,
            Subnet = new Network.Inputs.SubnetArgs { Id = args.PrivateEndpointSubnetId },
            PrivateLinkServiceConnections =
            {
                new Network.Inputs.PrivateLinkServiceConnectionArgs
                {
                    Name = $"psc-{args.VaultName}",
                    PrivateLinkServiceId = vault.Id,
                    GroupIds = { "vault" }
                }
            },
            Tags = NetworkComponent.ToInputMap(args.Tags)
        }, new CustomResourceOptions { Parent = this });

        _ = new Network.PrivateDnsZoneGroup($"{name}-dnsgrp", new Network.PrivateDnsZoneGroupArgs
        {
            PrivateDnsZoneGroupName = "vault",
            PrivateEndpointName = privateEndpoint.Name,
            ResourceGroupName = args.ResourceGroupName,
            PrivateDnsZoneConfigs =
            {
                new Network.Inputs.PrivateDnsZoneConfigArgs
                {
                    Name = "vault",
                    PrivateDnsZoneId = args.PrivateDnsZoneId
                }
            }
        }, new CustomResourceOptions { Parent = this });

        var roleDefinitionId = AzureBuiltInRoles.RoleDefinitionId(args.SubscriptionId, args.OfficerRoleGuid);
        for (var i = 0; i < args.OfficerObjectIds.Count; i++)
        {
            var officerId = args.OfficerObjectIds[i];
            _ = new Auth.RoleAssignment($"{name}-officer-{i}", new Auth.RoleAssignmentArgs
            {
                Scope = vault.Id,
                RoleDefinitionId = roleDefinitionId,
                PrincipalId = officerId
            }, new CustomResourceOptions { Parent = this });
        }

        _ = new Monitor.DiagnosticSetting($"{name}-audit", new Monitor.DiagnosticSettingArgs
        {
            Name = "audit",
            ResourceUri = vault.Id,
            WorkspaceId = args.LogAnalyticsWorkspaceId,
            Logs =
            {
                new Monitor.Inputs.LogSettingsArgs
                {
                    Category = "AuditEvent",
                    Enabled = true
                }
            }
        }, new CustomResourceOptions { Parent = this });

        VaultId = vault.Id;
        VaultName = vault.Name;
        VaultUri = vault.Properties.Apply(p => p.VaultUri ?? $"https://{args.VaultName}.vault.azure.net/");

        RegisterOutputs(new Dictionary<string, object?>
        {
            ["vaultId"] = VaultId,
            ["vaultName"] = VaultName,
            ["vaultUri"] = VaultUri
        });
    }
}
