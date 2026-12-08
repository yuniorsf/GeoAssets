using System.Text;
using Pulumi;
using K8sApiExt = Pulumi.Kubernetes.ApiExtensions;

namespace GeoAssets.Deploy.Core.Kubernetes;

public sealed record SecretSyncMapping(
    string KeyVaultSecretName,
    string KubernetesSecretKey);

public sealed record SecretProviderClassComponentArgs(
    string ResourceName,
    string Namespace,
    string SecretName,
    Input<string> KeyVaultName,
    Input<string> TenantId,
    Input<string> WorkloadIdentityClientId,
    IReadOnlyList<SecretSyncMapping> Secrets);

internal sealed class SecretProviderClassResourceArgs : K8sApiExt.CustomResourceArgs
{
    [Input("spec")]
    public Input<object>? Spec { get; set; }

    public SecretProviderClassResourceArgs()
        : base("secrets-store.csi.x-k8s.io/v1", "SecretProviderClass")
    {
    }
}

/// <summary>
/// Provisions a Secrets Store CSI Driver SecretProviderClass CRD backed by Azure Key Vault + Workload Identity.
/// </summary>
public sealed class SecretProviderClassComponent : ComponentResource
{
    public Output<string> Name { get; }

    public SecretProviderClassComponent(
        string name,
        SecretProviderClassComponentArgs args,
        ComponentResourceOptions? options = null)
        : base("geoassets:k8s:SecretProviderClass", name, options)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Secrets.Count == 0)
        {
            throw new ArgumentException("At least one secret mapping is required.", nameof(args));
        }

        var objectsYaml = BuildObjectsYaml(args.Secrets);
        var syncData = args.Secrets
            .Select(s => new Dictionary<string, object>
            {
                ["objectName"] = s.KeyVaultSecretName,
                ["key"] = s.KubernetesSecretKey
            })
            .Cast<object>()
            .ToArray();

        var spc = new K8sApiExt.CustomResource($"{name}-spc", new SecretProviderClassResourceArgs
        {
            Metadata = new Pulumi.Kubernetes.Types.Inputs.Meta.V1.ObjectMetaArgs
            {
                Name = args.ResourceName,
                Namespace = args.Namespace,
                Labels =
                {
                    { "app.kubernetes.io/part-of", "geoassets" },
                    { "app.kubernetes.io/managed-by", "pulumi" }
                }
            },
            Spec = Output.Tuple(args.KeyVaultName.ToOutput(), args.TenantId.ToOutput(), args.WorkloadIdentityClientId.ToOutput())
                .Apply(t => (object)new Dictionary<string, object>
                {
                    ["provider"] = "azure",
                    ["parameters"] = new Dictionary<string, object>
                    {
                        ["usePodIdentity"] = "false",
                        ["clientID"] = t.Item3,
                        ["keyvaultName"] = t.Item1,
                        ["tenantId"] = t.Item2,
                        ["objects"] = objectsYaml
                    },
                    ["secretObjects"] = new object[]
                    {
                        new Dictionary<string, object>
                        {
                            ["secretName"] = args.SecretName,
                            ["type"] = "Opaque",
                            ["data"] = syncData
                        }
                    }
                })
        }, new CustomResourceOptions { Parent = this });

        Name = spc.Metadata.Apply(m => m.Name ?? args.ResourceName);

        RegisterOutputs(new Dictionary<string, object?>
        {
            ["name"] = Name
        });
    }

    private static string BuildObjectsYaml(IReadOnlyList<SecretSyncMapping> secrets)
    {
        var sb = new StringBuilder();
        sb.AppendLine("array:");
        foreach (var secret in secrets)
        {
            sb.AppendLine("  - |");
            sb.AppendLine($"    objectName: {secret.KeyVaultSecretName}");
            sb.AppendLine("    objectType: secret");
        }

        return sb.ToString();
    }
}
