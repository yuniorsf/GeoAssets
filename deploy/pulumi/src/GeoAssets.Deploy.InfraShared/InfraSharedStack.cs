using GeoAssets.Deploy.Core.Azure;
using Pulumi;
using Acr = Pulumi.AzureNative.ContainerRegistry;
using Resources = Pulumi.AzureNative.Resources;

namespace GeoAssets.Deploy.InfraShared;

public sealed class InfraSharedStack : Stack
{
    [Output("resourceGroupName")]
    public Output<string> ResourceGroupName { get; }

    [Output("registryId")]
    public Output<string> RegistryId { get; }

    [Output("registryName")]
    public Output<string> RegistryName { get; }

    [Output("registryLoginServer")]
    public Output<string> RegistryLoginServer { get; }

    public InfraSharedStack()
    {
        var config = new Config();
        var namePrefix = config.Get("namePrefix") ?? "geoassets";
        var location = config.Get("location") ?? "brazilsouth";
        var owner = config.Require("owner");
        var registryName = config.Require("registryName");

        var tags = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["environment"] = "shared",
            ["workload"] = "geoassets",
            ["owner"] = owner,
            ["managed_by"] = "pulumi"
        };

        var rg = new Resources.ResourceGroup("shared-rg", new Resources.ResourceGroupArgs
        {
            ResourceGroupName = $"rg-{namePrefix}-shared",
            Location = location,
            Tags = NetworkComponent.ToInputMap(tags)
        });

        // Standard tier: Entra-only pulls (AcrPull for each AKS kubelet identity), no admin user, no anonymous pull.
        var registry = new Acr.Registry("shared-acr", new Acr.RegistryArgs
        {
            RegistryName = registryName,
            Location = location,
            ResourceGroupName = rg.Name,
            Sku = new Acr.Inputs.SkuArgs { Name = Acr.SkuName.Standard },
            AdminUserEnabled = false,
            AnonymousPullEnabled = false,
            Tags = NetworkComponent.ToInputMap(tags)
        }, new CustomResourceOptions
        {
            Protect = true
        });

        ResourceGroupName = rg.Name;
        RegistryId = registry.Id;
        RegistryName = registry.Name;
        RegistryLoginServer = registry.LoginServer;
    }
}
