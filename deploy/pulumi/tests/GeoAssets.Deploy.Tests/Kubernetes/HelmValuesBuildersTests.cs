using GeoAssets.Deploy.Core.Kubernetes;
using Xunit;

namespace GeoAssets.Deploy.Tests.Kubernetes;

public sealed class HelmValuesBuildersTests
{
    [Fact]
    public void Staging_And_Production_Derive_Distinct_Network_IPs_And_Enable_CSI_WorkloadIdentity()
    {
        var staging = HelmValuesBuilders.BuildAll(HelmEnvironmentContext.ForStaging());
        var production = HelmValuesBuilders.BuildAll(HelmEnvironmentContext.ForProduction());

        Assert.Equal(6, staging.Count);
        Assert.Equal(6, production.Count);

        // Staging gateway internal LB IP & AppGW subnet (10.41.*)
        var stgGwSvc = Assert.IsAssignableFrom<Dictionary<string, object?>>(staging["gateway"]["service"]);
        var stgGwAnn = Assert.IsAssignableFrom<Dictionary<string, object?>>(stgGwSvc["annotations"]);
        Assert.Equal("10.41.3.233", stgGwAnn["service.beta.kubernetes.io/azure-load-balancer-ipv4"]);

        var stgWebSvc = Assert.IsAssignableFrom<Dictionary<string, object?>>(staging["web"]["service"]);
        var stgWebAnn = Assert.IsAssignableFrom<Dictionary<string, object?>>(stgWebSvc["annotations"]);
        Assert.Equal("10.41.3.232", stgWebAnn["service.beta.kubernetes.io/azure-load-balancer-ipv4"]);

        // Production gateway internal LB IP & AppGW subnet (10.40.*)
        var prdGwSvc = Assert.IsAssignableFrom<Dictionary<string, object?>>(production["gateway"]["service"]);
        var prdGwAnn = Assert.IsAssignableFrom<Dictionary<string, object?>>(prdGwSvc["annotations"]);
        Assert.Equal("10.40.3.233", prdGwAnn["service.beta.kubernetes.io/azure-load-balancer-ipv4"]);

        var prdWebSvc = Assert.IsAssignableFrom<Dictionary<string, object?>>(production["web"]["service"]);
        var prdWebAnn = Assert.IsAssignableFrom<Dictionary<string, object?>>(prdWebSvc["annotations"]);
        Assert.Equal("10.40.3.232", prdWebAnn["service.beta.kubernetes.io/azure-load-balancer-ipv4"]);

        // CSI + Workload Identity enabled on kernel, silo-coelba, neutral-operator, field-service
        foreach (var release in new[] { "kernel", "silo-coelba", "neutral-operator", "field-service" })
        {
            var csi = Assert.IsAssignableFrom<Dictionary<string, object?>>(staging[release]["secretsStoreCsi"]);
            Assert.Equal(true, csi["enabled"]);
            Assert.Equal($"{release}-secrets", csi["secretProviderClass"]);

            var podLabels = Assert.IsAssignableFrom<Dictionary<string, object?>>(staging[release]["podLabels"]);
            Assert.Equal("true", podLabels["azure.workload.identity/use"]);
        }
    }

    [Fact]
    public void Kind_Profile_Configures_LocalRegistry_Traefik_Otel_And_SiloEgress()
    {
        var kind = HelmValuesBuilders.BuildAll(HelmEnvironmentContext.ForKind());

        Assert.Equal(6, kind.Count);
        Assert.Equal(1, kind["kernel"]["replicaCount"]);
        Assert.False(kind["kernel"].ContainsKey("secretsStoreCsi"));

        var kernelObs = Assert.IsAssignableFrom<Dictionary<string, object?>>(kind["kernel"]["observability"]);
        Assert.Equal(true, kernelObs["exportEnabled"]);

        var webIngress = Assert.IsAssignableFrom<Dictionary<string, object?>>(kind["web"]["ingress"]);
        Assert.Equal(true, webIngress["enabled"]);
        Assert.Equal("traefik", webIngress["className"]);
        Assert.Equal("localhost", webIngress["host"]);

        var siloBlock = Assert.IsAssignableFrom<Dictionary<string, object?>>(kind["silo-coelba"]["silo"]);
        Assert.Equal(HelmEnvironmentContext.DefaultKindCoelbaOrgId, siloBlock["organizationId"]);

        // YAML round-trip produces valid non-empty YAML for every release
        foreach (var (_, values) in kind)
        {
            var yaml = HelmValuesBuilders.SerializeToYaml(values);
            Assert.False(string.IsNullOrWhiteSpace(yaml));
            var parsed = GeoAssetsReleaseComponent.ParseYamlString(yaml);
            Assert.NotEmpty(parsed);
        }
    }
}
