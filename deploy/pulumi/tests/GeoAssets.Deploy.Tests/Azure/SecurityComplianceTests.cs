using GeoAssets.Deploy.Core.Azure;
using GeoAssets.Deploy.Core.Config;
using GeoAssets.Deploy.Tests.Mocks;
using Pulumi;
using Auth = Pulumi.AzureNative.Authorization;
using Aks = Pulumi.AzureNative.ContainerService;
using KeyVault = Pulumi.AzureNative.KeyVault;
using Monitor = Pulumi.AzureNative.Monitor;
using Network = Pulumi.AzureNative.Network;
using Pg = Pulumi.AzureNative.DBforPostgreSQL;
using Sb = Pulumi.AzureNative.ServiceBus;
using Xunit;

namespace GeoAssets.Deploy.Tests.Azure;

/// <summary>
/// Security and compliance assertions replacing trivy config and PR #307 audit checks.
/// </summary>
public sealed class SecurityComplianceTests
{
    internal static EnvironmentSpec CreateStagingSpec(bool tlsCertificatesImported) => new(
        Environment: "staging",
        NamePrefix: "geoassets",
        Location: "brazilsouth",
        Owner: "platform-team",
        AddressSpace: "10.41.0.0/16",
        KubernetesVersion: "1.32",
        AksSkuTier: "Free",
        SystemPool: new NodePoolSpec("Standard_D2s_v5", 1, 2),
        SharedPool: new NodePoolSpec("Standard_D4s_v5", 1, 3),
        ApiServerAuthorizedIpRanges: ["203.0.113.10/32"],
        AksAdminGroupObjectIds: ["11111111-1111-1111-1111-111111111111"],
        DeployerIpRanges: ["203.0.113.10/32"],
        KeyVaultOfficerObjectIds: ["22222222-2222-2222-2222-222222222222"],
        ServiceBusExtraIpRanges: [],
        AlertEmailAddresses: ["ops@example.com"],
        SharedPostgres: new PostgresSpec("Standard_B2s", "Burstable", 64),
        SharedDatabases: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["geoassets"] = "kernel-connection-string",
            ["geoassets_neutral_operator"] = "neutral-operator-connection-string"
        },
        AppHostName: "app.staging.example.com",
        ApiHostName: "api.staging.example.com",
        TlsCertificatesImported: tlsCertificatesImported,
        AppGatewayCapacity: new AppGatewayCapacitySpec(0, 2));

    private sealed class Pass1EnvStack : Stack
    {
        public Pass1EnvStack()
        {
            _ = new EnvironmentComponent("env", new EnvironmentComponentArgs(
                CreateStagingSpec(tlsCertificatesImported: false),
                "00000000-0000-0000-0000-000000000001",
                "00000000-0000-0000-0000-000000000002",
                "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-geoassets-shared/providers/Microsoft.ContainerRegistry/registries/acrgeoassetsshared"));
        }
    }

    private sealed class Pass2EnvStack : Stack
    {
        public Pass2EnvStack()
        {
            _ = new EnvironmentComponent("env", new EnvironmentComponentArgs(
                CreateStagingSpec(tlsCertificatesImported: true),
                "00000000-0000-0000-0000-000000000001",
                "00000000-0000-0000-0000-000000000002",
                "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-geoassets-shared/providers/Microsoft.ContainerRegistry/registries/acrgeoassetsshared"));
        }
    }

    [Fact]
    public async Task Pass1_Skips_AppGateway_And_Enforces_All_Security_Invariants()
    {
        var mocks = new PulumiTestMocks();
        var resources = await PulumiTestExtensions.RunStackAsync<Pass1EnvStack>(mocks);

        // Two-pass TLS: no Application Gateway before certificates are imported
        Assert.Empty(resources.OfType<Network.ApplicationGateway>());

        // Key Vaults: RBAC-only, purge protection, 90d soft delete, default Deny
        var vaults = resources.OfType<KeyVault.Vault>().ToList();
        Assert.Equal(2, vaults.Count); // app vault + separate TLS vault
        foreach (var vault in vaults)
        {
            var props = await vault.Properties.GetValueAsync();
            Assert.True(props.EnableRbacAuthorization);
            Assert.True(props.EnablePurgeProtection);
            Assert.Equal(90, props.SoftDeleteRetentionInDays);
            Assert.NotNull(props.NetworkAcls);
            Assert.Equal("Deny", props.NetworkAcls!.DefaultAction);
            Assert.Equal("None", props.NetworkAcls.Bypass);
        }

        // AKS: Entra RBAC only, local accounts off, Cilium overlay, Azure Policy + Workload Identity enabled
        var cluster = resources.OfType<Aks.ManagedCluster>().Single();
        Assert.True(await cluster.DisableLocalAccounts.GetValueAsync());
        Assert.True(await cluster.EnableRBAC.GetValueAsync());
        var aad = await cluster.AadProfile.GetValueAsync();
        Assert.True(aad?.EnableAzureRBAC);
        var aksCapture = mocks.CapturedResources.Single(r => r.Type == "azure-native:containerservice:ManagedCluster");
        Assert.True(aksCapture.Inputs.ContainsKey("networkProfile"), $"Keys: {string.Join(", ", aksCapture.Inputs.Keys)}");
        var netInputs = Assert.IsAssignableFrom<IDictionary<string, object>>(aksCapture.Inputs["networkProfile"]);
        Assert.Equal("azure", netInputs["networkPlugin"]?.ToString(), ignoreCase: true);
        Assert.Equal("overlay", netInputs["networkPluginMode"]?.ToString(), ignoreCase: true);
        Assert.Equal("cilium", netInputs["networkPolicy"]?.ToString(), ignoreCase: true);
        Assert.Equal("cilium", netInputs["networkDataplane"]?.ToString(), ignoreCase: true);
        var addons = await cluster.AddonProfiles.GetValueAsync();
        Assert.NotNull(addons);
        Assert.True(addons!["azurepolicy"].Enabled);
        Assert.True(addons["azureKeyvaultSecretsProvider"].Enabled);

        // Azure Policies: internal load balancers (Deny) and pod security restricted (Audit)
        var policies = resources.OfType<Auth.PolicyAssignment>().ToList();
        Assert.Equal(2, policies.Count);
        var policyIds = await Task.WhenAll(policies.Select(p => p.PolicyDefinitionId.GetValueAsync()));
        Assert.Contains(AzureBuiltInRoles.PolicyInternalLoadBalancers, policyIds);
        Assert.Contains(AzureBuiltInRoles.PolicySetPodSecurityRestricted, policyIds);

        // Postgres: private-only, 14d backups, jit=off, log_connections=on, log_checkpoints=on, connection_throttle=on
        var pg = resources.OfType<Pg.Server>().Single();
        var pgNet = await pg.Network.GetValueAsync();
        Assert.Equal("Disabled", pgNet?.PublicNetworkAccess);
        var pgBackup = await pg.Backup.GetValueAsync();
        Assert.Equal(14, pgBackup?.BackupRetentionDays);

        var pgConfigs = resources.OfType<Pg.Configuration>().ToList();
        var configMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var cfg in pgConfigs)
        {
            var cfgName = await cfg.Name.GetValueAsync();
            var cfgVal = await cfg.Value.GetValueAsync();
            configMap[cfgName] = cfgVal ?? string.Empty;
        }

        Assert.Equal("POSTGIS,PG_TRGM", configMap["azure.extensions"]);
        Assert.Equal("on", configMap["log_connections"]);
        Assert.Equal("on", configMap["log_checkpoints"]);
        Assert.Equal("on", configMap["connection_throttle.enable"]);
        Assert.Equal("off", configMap["jit"]);

        // Service Bus: TLS 1.2, 5 GB topic, 2 metric alerts (ActiveMessages + DeadletteredMessages)
        var sb = resources.OfType<Sb.Namespace>().Single();
        Assert.Equal("1.2", await sb.MinimumTlsVersion.GetValueAsync());
        var topic = resources.OfType<Sb.Topic>().Single();
        Assert.Equal(5120, await topic.MaxSizeInMegabytes.GetValueAsync());
        Assert.Equal(2, resources.OfType<Monitor.MetricAlert>().Count());
    }

    [Fact]
    public async Task Pass2_Provisions_WafV2_ApplicationGateway_In_Prevention_Mode()
    {
        var resources = await PulumiTestExtensions.RunStackAsync<Pass2EnvStack>();

        var waf = resources.OfType<Network.WebApplicationFirewallPolicy>().Single();
        var wafSettings = await waf.PolicySettings.GetValueAsync();
        Assert.Equal("Prevention", wafSettings?.Mode);
        Assert.Equal(false, wafSettings?.RequestBodyEnforcement);
        Assert.Equal(128, wafSettings?.RequestBodyInspectLimitInKB);

        var agw = resources.OfType<Network.ApplicationGateway>().Single();
        var sku = await agw.Sku.GetValueAsync();
        Assert.Equal("WAF_v2", sku?.Tier);
        var sslPolicy = await agw.SslPolicy.GetValueAsync();
        Assert.Equal("AppGwSslPolicy20220101S", sslPolicy?.PolicyName);
    }
}
