using GeoAssets.Deploy.Core.Config;
using Pulumi;
using Auth = Pulumi.AzureNative.Authorization;
using ManagedIdentity = Pulumi.AzureNative.ManagedIdentity;

namespace GeoAssets.Deploy.Core.Azure;

public sealed record WorkloadIdentityComponentArgs(
    string IdentityBaseName,
    string Location,
    Input<string> ResourceGroupName,
    string SubscriptionId,
    Input<string> OidcIssuerUrl,
    string Namespace,
    string Release,
    string? ServiceAccount,
    Input<string> KeyVaultId,
    IReadOnlyDictionary<string, string> Tags);

public sealed class WorkloadIdentityComponent : ComponentResource
{
    public Output<string> IdentityId { get; }
    public Output<string> ClientId { get; }
    public Output<string> PrincipalId { get; }
    public IReadOnlyList<string> FederatedSubjects { get; }

    public WorkloadIdentityComponent(string name, WorkloadIdentityComponentArgs args, ComponentResourceOptions? options = null)
        : base("geoassets:azure:WorkloadIdentity", name, options)
    {
        ArgumentNullException.ThrowIfNull(args);

        var serviceAccount = string.IsNullOrWhiteSpace(args.ServiceAccount) ? args.Release : args.ServiceAccount;
        var migrationsServiceAccount = $"{args.Release}-migrations";
        var primarySubject = $"system:serviceaccount:{args.Namespace}:{serviceAccount}";
        var migrationsSubject = $"system:serviceaccount:{args.Namespace}:{migrationsServiceAccount}";
        FederatedSubjects = [primarySubject, migrationsSubject];

        var identity = new ManagedIdentity.UserAssignedIdentity($"{name}-uami", new ManagedIdentity.UserAssignedIdentityArgs
        {
            ResourceName = $"id-{args.IdentityBaseName}",
            Location = args.Location,
            ResourceGroupName = args.ResourceGroupName,
            Tags = NetworkComponent.ToInputMap(args.Tags)
        }, new CustomResourceOptions { Parent = this });

        var primaryFic = new ManagedIdentity.FederatedIdentityCredential($"{name}-fic-app", new ManagedIdentity.FederatedIdentityCredentialArgs
        {
            FederatedIdentityCredentialResourceName = $"fic-{args.Namespace}-{serviceAccount}",
            ResourceName = identity.Name,
            ResourceGroupName = args.ResourceGroupName,
            Audiences = { "api://AzureADTokenExchange" },
            Issuer = args.OidcIssuerUrl,
            Subject = primarySubject
        }, new CustomResourceOptions { Parent = this });

        // Entra refuses concurrent federated-credential writes on one identity: serialize after primaryFic.
        _ = new ManagedIdentity.FederatedIdentityCredential($"{name}-fic-migrations", new ManagedIdentity.FederatedIdentityCredentialArgs
        {
            FederatedIdentityCredentialResourceName = $"fic-{args.Namespace}-{migrationsServiceAccount}",
            ResourceName = identity.Name,
            ResourceGroupName = args.ResourceGroupName,
            Audiences = { "api://AzureADTokenExchange" },
            Issuer = args.OidcIssuerUrl,
            Subject = migrationsSubject
        }, new CustomResourceOptions { Parent = this, DependsOn = { primaryFic } });

        _ = new Auth.RoleAssignment($"{name}-kv-secrets-user", new Auth.RoleAssignmentArgs
        {
            Scope = args.KeyVaultId,
            RoleDefinitionId = AzureBuiltInRoles.RoleDefinitionId(args.SubscriptionId, AzureBuiltInRoles.KeyVaultSecretsUser),
            PrincipalId = identity.PrincipalId,
            PrincipalType = Auth.PrincipalType.ServicePrincipal
        }, new CustomResourceOptions { Parent = this });

        IdentityId = identity.Id;
        ClientId = identity.ClientId;
        PrincipalId = identity.PrincipalId;

        RegisterOutputs(new Dictionary<string, object?>
        {
            ["identityId"] = IdentityId,
            ["clientId"] = ClientId,
            ["principalId"] = PrincipalId,
            ["federatedSubjects"] = FederatedSubjects
        });
    }
}
