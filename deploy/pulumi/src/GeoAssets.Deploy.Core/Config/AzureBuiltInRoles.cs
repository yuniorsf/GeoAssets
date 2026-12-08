namespace GeoAssets.Deploy.Core.Config;

/// <summary>
/// Built-in Azure RBAC role definition GUIDs and Azure Policy definition IDs used across GeoAssets environments.
/// Matches the constrained RBAC Administrator scope required by the deployment principal.
/// </summary>
public static class AzureBuiltInRoles
{
    public const string AcrPull = "7f951dda-4ed3-4680-a7ca-43fe172d538d";
    public const string NetworkContributor = "4d97b98b-1d4f-4787-a291-c67834d212e7";
    public const string KeyVaultSecretsUser = "4633458b-17de-408a-b874-0445c86b69e6";
    public const string KeyVaultSecretsOfficer = "b86a8fe4-44ce-4948-aee5-eccb2c155cd7";
    public const string KeyVaultCertificatesOfficer = "a4417e6f-fecd-4de8-b567-7b0420556985";

    /// <summary>Built-in Azure Policy: Kubernetes clusters should use internal load balancers.</summary>
    public const string PolicyInternalLoadBalancers =
        "/providers/Microsoft.Authorization/policyDefinitions/3fc4dc25-5baf-40d8-9b05-7fe74c1bc64e";

    /// <summary>Built-in Azure Policy Set: Kubernetes cluster pod security restricted standards for Linux-based workloads.</summary>
    public const string PolicySetPodSecurityRestricted =
        "/providers/Microsoft.Authorization/policySetDefinitions/42b8ef37-b724-4e24-bbc8-7a7708edfe00";

    public static string RoleDefinitionId(string subscriptionId, string roleGuid) =>
        $"/subscriptions/{subscriptionId}/providers/Microsoft.Authorization/roleDefinitions/{roleGuid}";
}
