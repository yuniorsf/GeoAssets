using GeoAssets.Deploy.Core.Kubernetes;
using GeoAssets.Deploy.Tests.Mocks;
using Pulumi;
using Helm = Pulumi.Kubernetes.Helm.V3;
using K8sApiExt = Pulumi.Kubernetes.ApiExtensions;
using Xunit;

namespace GeoAssets.Deploy.Tests.Kubernetes;

public sealed class WorkloadsComponentTests
{
    private static readonly string ValidDigest = "sha256:" + new string('1', 64);
    private static readonly string ValidMigrationsDigest = "sha256:" + new string('2', 64);

    private sealed class WorkloadsComponentsTestStack : Stack
    {
        public WorkloadsComponentsTestStack()
        {
            _ = new SecretProviderClassComponent("spc-kernel", new SecretProviderClassComponentArgs(
                "kernel-secrets",
                "geoassets",
                "kernel-secrets",
                "kv-geoassets-stg",
                "00000000-0000-0000-0000-000000000002",
                "client-id-kernel",
                [
                    new SecretSyncMapping("kernel-connection-string", "connectionString"),
                    new SecretSyncMapping("kernel-servicebus-connection-string", "serviceBusConnectionString")
                ]));

            _ = new GeoAssetsReleaseComponent("release-kernel", new GeoAssetsReleaseArgs(
                ReleaseName: "kernel",
                ChartPath: "/tmp/nonexistent-chart",
                Namespace: "geoassets",
                ImageRepository: "acrgeoassetsshared.azurecr.io/geoassets/server",
                ImageTag: "v1.0.0",
                ImageDigest: ValidDigest,
                HasMigrations: true,
                MigrationsRepository: "acrgeoassetsshared.azurecr.io/geoassets/migrations",
                MigrationsDigest: ValidMigrationsDigest,
                ValuesFilePaths: [],
                WorkloadIdentityClientId: "client-id-kernel",
                TimeoutSeconds: 1800,
                Description: "v1.0.0 (abc123)"));
        }
    }

    [Fact]
    public async Task SecretProviderClass_And_HelmRelease_Configure_CSI_Digests_And_WorkloadIdentity()
    {
        var resources = await PulumiTestExtensions.RunStackAsync<WorkloadsComponentsTestStack>();

        var spc = resources.OfType<K8sApiExt.CustomResource>().Single();
        var spcMeta = await spc.Metadata.GetValueAsync();
        Assert.Equal("kernel-secrets", spcMeta.Name);
        Assert.Equal("geoassets", spcMeta.Namespace);

        var release = resources.OfType<Helm.Release>().Single();
        Assert.Equal("kernel", await release.Name.GetValueAsync());
        Assert.Equal("geoassets", await release.Namespace.GetValueAsync());
        Assert.True(await release.WaitForJobs.GetValueAsync());
        Assert.False(await release.Atomic.GetValueAsync());
        Assert.Equal(1800, await release.Timeout.GetValueAsync());

        var values = await release.Values.GetValueAsync();
        Assert.NotNull(values);

        var image = Assert.IsAssignableFrom<IDictionary<string, object>>(values["image"]);
        Assert.Equal("acrgeoassetsshared.azurecr.io/geoassets/server", image["repository"]);
        Assert.Equal("v1.0.0", image["tag"]);
        Assert.Equal(ValidDigest, image["digest"]);

        var migrations = Assert.IsAssignableFrom<IDictionary<string, object>>(values["migrations"]);
        var migImage = Assert.IsAssignableFrom<IDictionary<string, object>>(migrations["image"]);
        Assert.Equal(ValidMigrationsDigest, migImage["digest"]);

        var sa = Assert.IsAssignableFrom<IDictionary<string, object>>(values["serviceAccount"]);
        var annotations = Assert.IsAssignableFrom<IDictionary<string, object>>(sa["annotations"]);
        Assert.Equal("client-id-kernel", annotations["azure.workload.identity/client-id"]);
    }

    private sealed class OtelTestStack : Stack
    {
        public OtelTestStack()
        {
            _ = new OtelCollectorComponent("otel", new OtelCollectorComponentArgs(
                "observability",
                "0.122.0",
                []));
        }
    }

    [Fact]
    public async Task OtelCollectorComponent_Creates_Dedicated_Namespace_And_HelmRelease()
    {
        var resources = await PulumiTestExtensions.RunStackAsync<OtelTestStack>();

        var ns = resources.OfType<Pulumi.Kubernetes.Core.V1.Namespace>().Single();
        var nsMeta = await ns.Metadata.GetValueAsync();
        Assert.Equal("observability", nsMeta.Name);

        var release = resources.OfType<Helm.Release>().Single();
        Assert.Equal("otel-collector", await release.Name.GetValueAsync());
        Assert.Equal("opentelemetry-collector", await release.Chart.GetValueAsync());
        Assert.Equal("0.122.0", await release.Version.GetValueAsync());
    }

    [Fact]
    public void DeepMerge_Combines_Nested_Yaml_Dictionaries_Without_Losing_Siblings()
    {
        var target = GeoAssetsReleaseComponent.ParseYamlString("""
            serviceAccount:
              create: true
              annotations:
                existing: "keep"
            replicas: 1
            """);
        var overlay = GeoAssetsReleaseComponent.ParseYamlString("""
            serviceAccount:
              annotations:
                azure.workload.identity/client-id: "abc"
            replicas: 2
            """);

        GeoAssetsReleaseComponent.DeepMerge(target, overlay);

        Assert.Equal("2", target["replicas"]?.ToString());
        var sa = Assert.IsAssignableFrom<Dictionary<string, object?>>(target["serviceAccount"]);
        Assert.Equal("true", sa["create"]?.ToString());
        var annotations = Assert.IsAssignableFrom<Dictionary<string, object?>>(sa["annotations"]);
        Assert.Equal("keep", annotations["existing"]?.ToString());
        Assert.Equal("abc", annotations["azure.workload.identity/client-id"]?.ToString());
    }
}
