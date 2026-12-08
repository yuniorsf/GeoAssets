using GeoAssets.Deploy.Core.Azure;
using GeoAssets.Deploy.Core.Config;
using GeoAssets.Deploy.Tests.Mocks;
using Pulumi;
using Aks = Pulumi.AzureNative.ContainerService;
using ManagedIdentity = Pulumi.AzureNative.ManagedIdentity;
using Pg = Pulumi.AzureNative.DBforPostgreSQL;
using Resources = Pulumi.AzureNative.Resources;
using Sb = Pulumi.AzureNative.ServiceBus;
using Xunit;

namespace GeoAssets.Deploy.Tests.Azure;

public sealed class SiloComponentTests
{
    private sealed class CoelbaSiloTestStack : Stack
    {
        public SiloComponent Silo { get; }

        public CoelbaSiloTestStack()
        {
            var env = new EnvironmentComponent("env", new EnvironmentComponentArgs(
                SecurityComplianceTests.CreateStagingSpec(tlsCertificatesImported: false),
                "00000000-0000-0000-0000-000000000001",
                "00000000-0000-0000-0000-000000000002",
                "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-geoassets-shared/providers/Microsoft.ContainerRegistry/registries/acrgeoassetsshared"));

            Silo = new SiloComponent("silo-coelba", new SiloComponentArgs(
                env.SiloPlatform,
                new SiloSpec(
                    Name: "coelba",
                    TenantDomain: "coelba.staging.example.com",
                    NodePool: new NodePoolSpec("Standard_D4s_v5", 1, 2),
                    Postgres: new PostgresSpec("Standard_D2ds_v5", "GeneralPurpose", 64))));
        }
    }

    [Fact]
    public async Task SiloComponent_Provisions_Pool_Database_Filter_And_FederatedSubjects()
    {
        var resources = await PulumiTestExtensions.RunStackAsync<CoelbaSiloTestStack>();

        // Resource group dedicated to the silo
        var rgs = resources.OfType<Resources.ResourceGroup>().ToList();
        var rgNames = await Task.WhenAll(rgs.Select(r => r.Name.GetValueAsync()));
        Assert.Contains("rg-geoassets-stg-silo-coelba", rgNames);

        // Tainted node pool for the silo
        var siloPool = resources.OfType<Aks.AgentPool>()
            .Single(p => p.GetResourceName() == "silo-coelba-pool");
        var poolLabels = await siloPool.NodeLabels.GetValueAsync();
        var poolTaints = await siloPool.NodeTaints.GetValueAsync();
        Assert.NotNull(poolLabels);
        Assert.Equal("coelba", poolLabels["geoassets.io/silo"]);
        Assert.Contains("geoassets.io/silo=coelba:NoSchedule", poolTaints);

        // Federated identity credentials for both pods and pre-upgrade migration Jobs
        var fics = resources.OfType<ManagedIdentity.FederatedIdentityCredential>()
            .Where(f => f.GetResourceName().StartsWith("silo-coelba-id-", StringComparison.Ordinal))
            .ToList();
        var subjects = await Task.WhenAll(fics.Select(f => f.Subject.GetValueAsync()));
        Assert.Contains("system:serviceaccount:geoassets:silo-coelba", subjects);
        Assert.Contains("system:serviceaccount:geoassets:silo-coelba-migrations", subjects);

        // Service Bus $Default correlation filter on silo-coelba-apply
        var applyRule = resources.OfType<Sb.Rule>()
            .Single(r => r.GetResourceName() == "silo-coelba-sb-rule-silo-coelba-apply");
        var correlationFilter = await applyRule.CorrelationFilter.GetValueAsync();
        Assert.NotNull(correlationFilter);
        Assert.Equal(WorkflowMessageTypes.MutationBatchRequested, correlationFilter!.Label);
        Assert.NotNull(correlationFilter.Properties);
        Assert.Equal("coelba.staging.example.com", correlationFilter.Properties["catalogInstanceId"]);

        // Silo Postgres database
        var dbs = resources.OfType<Pg.Database>().ToList();
        var dbNames = await Task.WhenAll(dbs.Select(d => d.Name.GetValueAsync()));
        Assert.Contains("geoassets_coelba", dbNames);
    }
}
