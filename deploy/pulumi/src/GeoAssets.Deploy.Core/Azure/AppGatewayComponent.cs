using GeoAssets.Deploy.Core.Config;
using Pulumi;
using Auth = Pulumi.AzureNative.Authorization;
using ManagedIdentity = Pulumi.AzureNative.ManagedIdentity;
using Monitor = Pulumi.AzureNative.Monitor;
using Network = Pulumi.AzureNative.Network;

namespace GeoAssets.Deploy.Core.Azure;

public sealed record AppGatewayComponentArgs(
    string BaseName,
    string Location,
    Input<string> ResourceGroupName,
    string SubscriptionId,
    Input<string> SubnetId,
    IReadOnlyList<string> Zones,
    int MinCapacity,
    int MaxCapacity,
    Input<string> TlsKeyVaultId,
    Input<string> LogAnalyticsWorkspaceId,
    IReadOnlyList<SiteSpec> Sites,
    int RequestTimeoutSeconds,
    IReadOnlyDictionary<string, string> Tags);

public sealed class AppGatewayComponent : ComponentResource
{
    public Output<string> AppGatewayId { get; }
    public Output<string> PublicIpAddress { get; }

    public AppGatewayComponent(string name, AppGatewayComponentArgs args, ComponentResourceOptions? options = null)
        : base("geoassets:azure:AppGateway", name, options)
    {
        ArgumentNullException.ThrowIfNull(args);

        var publicIp = new Network.PublicIPAddress($"{name}-pip", new Network.PublicIPAddressArgs
        {
            PublicIpAddressName = $"pip-agw-{args.BaseName}",
            Location = args.Location,
            ResourceGroupName = args.ResourceGroupName,
            PublicIPAllocationMethod = Network.IPAllocationMethod.Static,
            Sku = new Network.Inputs.PublicIPAddressSkuArgs
            {
                Name = Network.PublicIPAddressSkuName.Standard
            },
            Zones = AksComponent.ToInputList(args.Zones),
            Tags = NetworkComponent.ToInputMap(args.Tags)
        }, new CustomResourceOptions { Parent = this });

        var identity = new ManagedIdentity.UserAssignedIdentity($"{name}-id", new ManagedIdentity.UserAssignedIdentityArgs
        {
            ResourceName = $"id-agw-{args.BaseName}",
            Location = args.Location,
            ResourceGroupName = args.ResourceGroupName,
            Tags = NetworkComponent.ToInputMap(args.Tags)
        }, new CustomResourceOptions { Parent = this });

        var kvRole = new Auth.RoleAssignment($"{name}-kv-role", new Auth.RoleAssignmentArgs
        {
            Scope = args.TlsKeyVaultId,
            RoleDefinitionId = AzureBuiltInRoles.RoleDefinitionId(args.SubscriptionId, AzureBuiltInRoles.KeyVaultSecretsUser),
            PrincipalId = identity.PrincipalId,
            PrincipalType = Auth.PrincipalType.ServicePrincipal
        }, new CustomResourceOptions { Parent = this });

        var wafPolicy = new Network.WebApplicationFirewallPolicy($"{name}-waf", new Network.WebApplicationFirewallPolicyArgs
        {
            PolicyName = $"waf-{args.BaseName}",
            Location = args.Location,
            ResourceGroupName = args.ResourceGroupName,
            PolicySettings = new Network.Inputs.PolicySettingsArgs
            {
                State = Network.WebApplicationFirewallEnabledState.Enabled,
                Mode = Network.WebApplicationFirewallMode.Prevention,
                RequestBodyCheck = true,
                RequestBodyInspectLimitInKB = 128,
                RequestBodyEnforcement = false,
                MaxRequestBodySizeInKb = 2000,
                FileUploadLimitInMb = 100
            },
            ManagedRules = new Network.Inputs.ManagedRulesDefinitionArgs
            {
                ManagedRuleSets =
                {
                    new Network.Inputs.ManagedRuleSetArgs
                    {
                        RuleSetType = "Microsoft_DefaultRuleSet",
                        RuleSetVersion = "2.1"
                    }
                }
            },
            Tags = NetworkComponent.ToInputMap(args.Tags)
        }, new CustomResourceOptions { Parent = this });

        var agwName = $"agw-{args.BaseName}";
        var agwResourceIdPrefix = Output.Format($"/subscriptions/{args.SubscriptionId}/resourceGroups/{args.ResourceGroupName}/providers/Microsoft.Network/applicationGateways/{agwName}");

        var sslCertificates = new InputList<Network.Inputs.ApplicationGatewaySslCertificateArgs>();
        var backendPools = new InputList<Network.Inputs.ApplicationGatewayBackendAddressPoolArgs>();
        var probes = new InputList<Network.Inputs.ApplicationGatewayProbeArgs>();
        var backendSettings = new InputList<Network.Inputs.ApplicationGatewayBackendHttpSettingsArgs>();
        var httpListeners = new InputList<Network.Inputs.ApplicationGatewayHttpListenerArgs>();
        var redirects = new InputList<Network.Inputs.ApplicationGatewayRedirectConfigurationArgs>();
        var routingRules = new InputList<Network.Inputs.ApplicationGatewayRequestRoutingRuleArgs>();

        var orderedSites = args.Sites.OrderBy(static s => s.Name, StringComparer.Ordinal).ToList();
        for (var i = 0; i < orderedSites.Count; i++)
        {
            var site = orderedSites[i];
            var priority = 100 + i * 10;

            sslCertificates.Add(new Network.Inputs.ApplicationGatewaySslCertificateArgs
            {
                Name = site.Name,
                KeyVaultSecretId = site.CertificateKeyVaultSecretId
            });

            backendPools.Add(new Network.Inputs.ApplicationGatewayBackendAddressPoolArgs
            {
                Name = site.Name,
                BackendAddresses =
                {
                    new Network.Inputs.ApplicationGatewayBackendAddressArgs
                    {
                        IpAddress = site.BackendIpAddress
                    }
                }
            });

            probes.Add(new Network.Inputs.ApplicationGatewayProbeArgs
            {
                Name = site.Name,
                Protocol = Network.ApplicationGatewayProtocol.Http,
                Host = site.HostName,
                Path = site.ProbePath,
                Interval = 30,
                Timeout = 30,
                UnhealthyThreshold = 3,
                Match = new Network.Inputs.ApplicationGatewayProbeHealthResponseMatchArgs
                {
                    StatusCodes = { "200-399" }
                }
            });

            backendSettings.Add(new Network.Inputs.ApplicationGatewayBackendHttpSettingsArgs
            {
                Name = site.Name,
                Protocol = Network.ApplicationGatewayProtocol.Http,
                Port = site.BackendPort,
                CookieBasedAffinity = Network.ApplicationGatewayCookieBasedAffinity.Disabled,
                RequestTimeout = args.RequestTimeoutSeconds,
                Probe = new Network.Inputs.SubResourceArgs
                {
                    Id = Output.Format($"{agwResourceIdPrefix}/probes/{site.Name}")
                }
            });

            httpListeners.Add(new Network.Inputs.ApplicationGatewayHttpListenerArgs
            {
                Name = $"{site.Name}-https",
                FrontendIPConfiguration = new Network.Inputs.SubResourceArgs
                {
                    Id = Output.Format($"{agwResourceIdPrefix}/frontendIPConfigurations/public")
                },
                FrontendPort = new Network.Inputs.SubResourceArgs
                {
                    Id = Output.Format($"{agwResourceIdPrefix}/frontendPorts/https")
                },
                Protocol = Network.ApplicationGatewayProtocol.Https,
                HostName = site.HostName,
                RequireServerNameIndication = true,
                SslCertificate = new Network.Inputs.SubResourceArgs
                {
                    Id = Output.Format($"{agwResourceIdPrefix}/sslCertificates/{site.Name}")
                }
            });

            httpListeners.Add(new Network.Inputs.ApplicationGatewayHttpListenerArgs
            {
                Name = $"{site.Name}-http",
                FrontendIPConfiguration = new Network.Inputs.SubResourceArgs
                {
                    Id = Output.Format($"{agwResourceIdPrefix}/frontendIPConfigurations/public")
                },
                FrontendPort = new Network.Inputs.SubResourceArgs
                {
                    Id = Output.Format($"{agwResourceIdPrefix}/frontendPorts/http")
                },
                Protocol = Network.ApplicationGatewayProtocol.Http,
                HostName = site.HostName
            });

            redirects.Add(new Network.Inputs.ApplicationGatewayRedirectConfigurationArgs
            {
                Name = $"{site.Name}-to-https",
                RedirectType = Network.ApplicationGatewayRedirectType.Permanent,
                TargetListener = new Network.Inputs.SubResourceArgs
                {
                    Id = Output.Format($"{agwResourceIdPrefix}/httpListeners/{site.Name}-https")
                },
                IncludePath = true,
                IncludeQueryString = true
            });

            routingRules.Add(new Network.Inputs.ApplicationGatewayRequestRoutingRuleArgs
            {
                Name = $"{site.Name}-https",
                Priority = priority,
                RuleType = Network.ApplicationGatewayRequestRoutingRuleType.Basic,
                HttpListener = new Network.Inputs.SubResourceArgs
                {
                    Id = Output.Format($"{agwResourceIdPrefix}/httpListeners/{site.Name}-https")
                },
                BackendAddressPool = new Network.Inputs.SubResourceArgs
                {
                    Id = Output.Format($"{agwResourceIdPrefix}/backendAddressPools/{site.Name}")
                },
                BackendHttpSettings = new Network.Inputs.SubResourceArgs
                {
                    Id = Output.Format($"{agwResourceIdPrefix}/backendHttpSettingsCollection/{site.Name}")
                }
            });

            routingRules.Add(new Network.Inputs.ApplicationGatewayRequestRoutingRuleArgs
            {
                Name = $"{site.Name}-http",
                Priority = priority + 1000,
                RuleType = Network.ApplicationGatewayRequestRoutingRuleType.Basic,
                HttpListener = new Network.Inputs.SubResourceArgs
                {
                    Id = Output.Format($"{agwResourceIdPrefix}/httpListeners/{site.Name}-http")
                },
                RedirectConfiguration = new Network.Inputs.SubResourceArgs
                {
                    Id = Output.Format($"{agwResourceIdPrefix}/redirectConfigurations/{site.Name}-to-https")
                }
            });
        }

        var gateway = new Network.ApplicationGateway($"{name}-agw", new Network.ApplicationGatewayArgs
        {
            ApplicationGatewayName = agwName,
            Location = args.Location,
            ResourceGroupName = args.ResourceGroupName,
            Zones = AksComponent.ToInputList(args.Zones),
            FirewallPolicy = new Network.Inputs.SubResourceArgs { Id = wafPolicy.Id },
            ForceFirewallPolicyAssociation = true,
            EnableHttp2 = true,
            Sku = new Network.Inputs.ApplicationGatewaySkuArgs
            {
                Name = Network.ApplicationGatewaySkuName.WAF_v2,
                Tier = Network.ApplicationGatewayTier.WAF_v2
            },
            AutoscaleConfiguration = new Network.Inputs.ApplicationGatewayAutoscaleConfigurationArgs
            {
                MinCapacity = args.MinCapacity,
                MaxCapacity = args.MaxCapacity
            },
            Identity = new Network.Inputs.ManagedServiceIdentityArgs
            {
                Type = Network.ResourceIdentityType.UserAssigned,
                UserAssignedIdentities = { identity.Id }
            },
            SslPolicy = new Network.Inputs.ApplicationGatewaySslPolicyArgs
            {
                PolicyType = Network.ApplicationGatewaySslPolicyType.Predefined,
                PolicyName = Network.ApplicationGatewaySslPolicyName.AppGwSslPolicy20220101S
            },
            GatewayIPConfigurations =
            {
                new Network.Inputs.ApplicationGatewayIPConfigurationArgs
                {
                    Name = "gateway",
                    Subnet = new Network.Inputs.SubResourceArgs { Id = args.SubnetId }
                }
            },
            FrontendIPConfigurations =
            {
                new Network.Inputs.ApplicationGatewayFrontendIPConfigurationArgs
                {
                    Name = "public",
                    PublicIPAddress = new Network.Inputs.SubResourceArgs { Id = publicIp.Id }
                }
            },
            FrontendPorts =
            {
                new Network.Inputs.ApplicationGatewayFrontendPortArgs { Name = "http", Port = 80 },
                new Network.Inputs.ApplicationGatewayFrontendPortArgs { Name = "https", Port = 443 }
            },
            SslCertificates = sslCertificates,
            BackendAddressPools = backendPools,
            Probes = probes,
            BackendHttpSettingsCollection = backendSettings,
            HttpListeners = httpListeners,
            RedirectConfigurations = redirects,
            RequestRoutingRules = routingRules,
            Tags = NetworkComponent.ToInputMap(args.Tags)
        }, new CustomResourceOptions
        {
            Parent = this,
            DependsOn = { kvRole }
        });

        _ = new Monitor.DiagnosticSetting($"{name}-logs", new Monitor.DiagnosticSettingArgs
        {
            Name = "logs",
            ResourceUri = gateway.Id,
            WorkspaceId = args.LogAnalyticsWorkspaceId,
            Logs =
            {
                new Monitor.Inputs.LogSettingsArgs { Category = "ApplicationGatewayAccessLog", Enabled = true },
                new Monitor.Inputs.LogSettingsArgs { Category = "ApplicationGatewayFirewallLog", Enabled = true }
            }
        }, new CustomResourceOptions { Parent = this });

        AppGatewayId = gateway.Id;
        PublicIpAddress = publicIp.IpAddress.Apply(ip => ip ?? string.Empty);

        RegisterOutputs(new Dictionary<string, object?>
        {
            ["appGatewayId"] = AppGatewayId,
            ["publicIpAddress"] = PublicIpAddress
        });
    }
}
