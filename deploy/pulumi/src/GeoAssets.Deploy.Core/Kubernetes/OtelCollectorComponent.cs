using Pulumi;
using CoreInputs = Pulumi.Kubernetes.Types.Inputs.Core.V1;
using Helm = Pulumi.Kubernetes.Helm.V3;
using HelmInputs = Pulumi.Kubernetes.Types.Inputs.Helm.V3;
using K8sCore = Pulumi.Kubernetes.Core.V1;

namespace GeoAssets.Deploy.Core.Kubernetes;

public sealed record OtelCollectorComponentArgs(
    string Namespace,
    string ChartVersion,
    IReadOnlyList<string> ValuesFilePaths);

/// <summary>
/// Deploys the OpenTelemetry Collector in its dedicated observability namespace via Helm.V3.Release.
/// </summary>
public sealed class OtelCollectorComponent : ComponentResource
{
    public Output<string> NamespaceName { get; }
    public Output<string> ReleaseName { get; }

    public OtelCollectorComponent(
        string name,
        OtelCollectorComponentArgs args,
        ComponentResourceOptions? options = null)
        : base("geoassets:k8s:OtelCollector", name, options)
    {
        ArgumentNullException.ThrowIfNull(args);

        var ns = new K8sCore.Namespace($"{name}-ns", new CoreInputs.NamespaceArgs
        {
            Metadata = new Pulumi.Kubernetes.Types.Inputs.Meta.V1.ObjectMetaArgs
            {
                Name = args.Namespace,
                Labels =
                {
                    { "app.kubernetes.io/part-of", "geoassets" },
                    { "app.kubernetes.io/component", "observability" },
                    { "app.kubernetes.io/managed-by", "pulumi" }
                }
            }
        }, new CustomResourceOptions { Parent = this });

        var merged = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var path in args.ValuesFilePaths)
        {
            if (File.Exists(path))
            {
                GeoAssetsReleaseComponent.DeepMerge(merged, GeoAssetsReleaseComponent.ParseYamlFile(path));
            }
        }

        var values = new InputMap<object>();
        foreach (var (key, value) in merged)
        {
            if (value is not null)
            {
                values[key] = value;
            }
        }

        var release = new Helm.Release($"{name}-release", new HelmInputs.ReleaseArgs
        {
            Name = "otel-collector",
            Chart = "opentelemetry-collector",
            Version = args.ChartVersion,
            Namespace = ns.Metadata.Apply(m => m.Name ?? args.Namespace),
            RepositoryOpts = new HelmInputs.RepositoryOptsArgs
            {
                Repo = "https://open-telemetry.github.io/opentelemetry-helm-charts"
            },
            Values = values,
            WaitForJobs = true,
            Timeout = 600,
            MaxHistory = 10
        }, new CustomResourceOptions { Parent = this });

        NamespaceName = ns.Metadata.Apply(m => m.Name ?? args.Namespace);
        ReleaseName = release.Name;

        RegisterOutputs(new Dictionary<string, object?>
        {
            ["namespaceName"] = NamespaceName,
            ["releaseName"] = ReleaseName
        });
    }
}
