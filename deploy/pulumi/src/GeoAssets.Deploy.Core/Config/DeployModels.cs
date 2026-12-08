namespace GeoAssets.Deploy.Core.Config;

public static class WorkflowMessageTypes
{
    public const string OrderStateChanged = "geoassets.workflow.order-state-changed.v1";
    public const string MutationBatchRequested = "geoassets.assets.mutation-batch-requested.v1";
    public const string MutationBatchApplied = "geoassets.assets.mutation-batch-applied.v1";
    public const string MutationBatchRejected = "geoassets.assets.mutation-batch-rejected.v1";
}

public sealed record NodePoolSpec(
    string VmSize,
    int MinCount,
    int MaxCount);

public sealed record PostgresSpec(
    string SkuName,
    string SkuTier,
    int StorageSizeGb,
    bool HighAvailability = false,
    int AdministratorPasswordVersion = 1,
    int MaxPoolSize = 30,
    bool GeoRedundantBackup = false,
    string PostgresVersion = "16",
    string AdministratorLogin = "postgres",
    string AvailabilityZone = "1");

public sealed record AppGatewayCapacitySpec(
    int Min,
    int Max);

public sealed record ServiceBusSubscriptionSpec(
    string Label,
    IReadOnlyDictionary<string, string>? Properties = null);

public sealed record SiloSpec(
    string Name,
    string TenantDomain,
    NodePoolSpec NodePool,
    PostgresSpec Postgres,
    string? ServiceAccount = null);

public sealed record EnvironmentSpec(
    string Environment,
    string NamePrefix,
    string Location,
    string Owner,
    string AddressSpace,
    string KubernetesVersion,
    string AksSkuTier,
    NodePoolSpec SystemPool,
    NodePoolSpec SharedPool,
    IReadOnlyList<string> ApiServerAuthorizedIpRanges,
    IReadOnlyList<string> AksAdminGroupObjectIds,
    IReadOnlyList<string> DeployerIpRanges,
    IReadOnlyList<string> KeyVaultOfficerObjectIds,
    IReadOnlyList<string> ServiceBusExtraIpRanges,
    IReadOnlyList<string> AlertEmailAddresses,
    PostgresSpec SharedPostgres,
    IReadOnlyDictionary<string, string> SharedDatabases,
    string AppHostName,
    string ApiHostName,
    bool TlsCertificatesImported,
    AppGatewayCapacitySpec AppGatewayCapacity,
    int LogRetentionDays = 30,
    double LogDailyQuotaGb = 1.0,
    string PodCidr = "10.244.0.0/16",
    string ServiceCidr = "10.245.0.0/16",
    string WorkloadNamespace = "geoassets",
    string KernelCatalogInstanceId = "default",
    string KernelRelease = "kernel",
    string? KernelServiceAccount = null,
    string NeutralOperatorRelease = "neutral-operator",
    string? NeutralOperatorServiceAccount = null,
    string FieldServiceRelease = "field-service",
    string? FieldServiceServiceAccount = null,
    string AppCertificateName = "app-tls",
    string ApiCertificateName = "api-tls",
    string? WebBackendIpAddress = null,
    string? GatewayBackendIpAddress = null,
    int RequestTimeoutSeconds = 120);

public sealed record SiteSpec(
    string Name,
    string HostName,
    Pulumi.Input<string> CertificateKeyVaultSecretId,
    string BackendIpAddress,
    int BackendPort,
    string ProbePath);
