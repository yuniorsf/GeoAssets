using System.Security.Cryptography;
using System.Text;
using GeoAssets.Deploy.Core.Config;
using Pulumi;
using KeyVault = Pulumi.AzureNative.KeyVault;
using Pg = Pulumi.AzureNative.DBforPostgreSQL;
using Random = Pulumi.Random;

namespace GeoAssets.Deploy.Core.Azure;

public sealed record PostgresComponentArgs(
    string ServerName,
    string Location,
    Input<string> ResourceGroupName,
    Input<string> DelegatedSubnetId,
    Input<string> PrivateDnsZoneId,
    PostgresSpec Spec,
    IReadOnlyDictionary<string, string> Databases,
    Input<string> KeyVaultName,
    Input<string> KeyVaultResourceGroupName,
    IReadOnlyDictionary<string, string> Tags);

public sealed class PostgresComponent : ComponentResource
{
    private static readonly string[] RequiredExtensions = ["POSTGIS", "PG_TRGM"];

    public Output<string> ServerId { get; }
    public Output<string> Fqdn { get; }
    public string PasswordRotationFingerprint { get; }

    public PostgresComponent(string name, PostgresComponentArgs args, ComponentResourceOptions? options = null)
        : base("geoassets:azure:Postgres", name, options)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Databases.Count == 0)
        {
            throw new ArgumentException("At least one database must be configured.", nameof(args));
        }

        // Rotation fingerprint follows administrator_password_version, sorted database names, and max_pool_size.
        var dbList = string.Join(",", args.Databases.Keys.OrderBy(static k => k, StringComparer.Ordinal));
        var fingerprintInput = $"{args.Spec.AdministratorPasswordVersion}|{dbList}|{args.Spec.MaxPoolSize}";
        PasswordRotationFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprintInput)))[..12].ToLowerInvariant();

        var adminPassword = new Random.RandomPassword($"{name}-admin-pwd", new Random.RandomPasswordArgs
        {
            Length = 40,
            Special = false,
            MinUpper = 2,
            MinLower = 2,
            MinNumeric = 2,
            Keepers = { { "rotation", PasswordRotationFingerprint } }
        }, new CustomResourceOptions
        {
            Parent = this,
            AdditionalSecretOutputs = { "result" }
        });

        var serverArgs = new Pg.ServerArgs
        {
            ServerName = args.ServerName,
            Location = args.Location,
            ResourceGroupName = args.ResourceGroupName,
            Version = args.Spec.PostgresVersion,
            Sku = new Pg.Inputs.SkuArgs
            {
                Name = args.Spec.SkuName,
                Tier = ParseSkuTier(args.Spec.SkuTier)
            },
            Storage = new Pg.Inputs.StorageArgs
            {
                StorageSizeGB = args.Spec.StorageSizeGb,
                AutoGrow = Pg.StorageAutoGrow.Enabled
            },
            AvailabilityZone = args.Spec.AvailabilityZone,
            Network = new Pg.Inputs.NetworkArgs
            {
                DelegatedSubnetResourceId = args.DelegatedSubnetId,
                PrivateDnsZoneArmResourceId = args.PrivateDnsZoneId,
                PublicNetworkAccess = Pg.ServerPublicNetworkAccessState.Disabled
            },
            Backup = new Pg.Inputs.BackupArgs
            {
                BackupRetentionDays = 14,
                GeoRedundantBackup = args.Spec.GeoRedundantBackup
                    ? Pg.GeoRedundantBackupEnum.Enabled
                    : Pg.GeoRedundantBackupEnum.Disabled
            },
            AdministratorLogin = args.Spec.AdministratorLogin,
            AdministratorLoginPassword = adminPassword.Result,
            AuthConfig = new Pg.Inputs.AuthConfigArgs
            {
                PasswordAuth = Pg.PasswordAuthEnum.Enabled,
                ActiveDirectoryAuth = Pg.ActiveDirectoryAuthEnum.Disabled
            },
            HighAvailability = args.Spec.HighAvailability
                ? new Pg.Inputs.HighAvailabilityArgs { Mode = Pg.HighAvailabilityMode.ZoneRedundant }
                : new Pg.Inputs.HighAvailabilityArgs { Mode = Pg.HighAvailabilityMode.Disabled },
            // Tuesday 06:00 UTC (03:00 Brasília): never overlaps AKS weekend windows.
            MaintenanceWindow = new Pg.Inputs.MaintenanceWindowArgs
            {
                CustomWindow = "Enabled",
                DayOfWeek = 2,
                StartHour = 6,
                StartMinute = 0
            },
            Tags = NetworkComponent.ToInputMap(args.Tags)
        };

        var server = new Pg.Server($"{name}-pg", serverArgs, new CustomResourceOptions
        {
            Parent = this,
            Protect = true,
            IgnoreChanges = { "availabilityZone", "highAvailability.standbyAvailabilityZone", "storage.storageSizeGB" }
        });

        // Server parameters serialized one at a time: Azure refuses concurrent parameter writes.
        var extensionsCfg = new Pg.Configuration($"{name}-cfg-extensions", new Pg.ConfigurationArgs
        {
            ConfigurationName = "azure.extensions",
            ServerName = server.Name,
            ResourceGroupName = args.ResourceGroupName,
            Source = "user-override",
            Value = string.Join(",", RequiredExtensions)
        }, new CustomResourceOptions { Parent = this });

        var logConnectionsCfg = new Pg.Configuration($"{name}-cfg-log-connections", new Pg.ConfigurationArgs
        {
            ConfigurationName = "log_connections",
            ServerName = server.Name,
            ResourceGroupName = args.ResourceGroupName,
            Source = "user-override",
            Value = "on"
        }, new CustomResourceOptions { Parent = this, DependsOn = { extensionsCfg } });

        var logCheckpointsCfg = new Pg.Configuration($"{name}-cfg-log-checkpoints", new Pg.ConfigurationArgs
        {
            ConfigurationName = "log_checkpoints",
            ServerName = server.Name,
            ResourceGroupName = args.ResourceGroupName,
            Source = "user-override",
            Value = "on"
        }, new CustomResourceOptions { Parent = this, DependsOn = { logConnectionsCfg } });

        var throttleCfg = new Pg.Configuration($"{name}-cfg-conn-throttle", new Pg.ConfigurationArgs
        {
            ConfigurationName = "connection_throttle.enable",
            ServerName = server.Name,
            ResourceGroupName = args.ResourceGroupName,
            Source = "user-override",
            Value = "on"
        }, new CustomResourceOptions { Parent = this, DependsOn = { logCheckpointsCfg } });

        // XD01-605: short spatial reads pay ~1s JIT penalty; keep jit=off.
        var jitCfg = new Pg.Configuration($"{name}-cfg-jit", new Pg.ConfigurationArgs
        {
            ConfigurationName = "jit",
            ServerName = server.Name,
            ResourceGroupName = args.ResourceGroupName,
            Source = "user-override",
            Value = "off"
        }, new CustomResourceOptions { Parent = this, DependsOn = { throttleCfg } });

        foreach (var (dbName, secretName) in args.Databases)
        {
            var db = new Pg.Database($"{name}-db-{dbName}", new Pg.DatabaseArgs
            {
                DatabaseName = dbName,
                ServerName = server.Name,
                ResourceGroupName = args.ResourceGroupName,
                Charset = "UTF8",
                Collation = "en_US.utf8"
            }, new CustomResourceOptions
            {
                Parent = this,
                Protect = true,
                DependsOn = { jitCfg }
            });

            var connString = Output.CreateSecret(
                Output.Format(
                    $"Host={server.FullyQualifiedDomainName};Port=5432;Database={db.Name};Username={args.Spec.AdministratorLogin};Password={adminPassword.Result};SSL Mode=VerifyFull;Maximum Pool Size={args.Spec.MaxPoolSize}"));

            _ = new KeyVault.Secret($"{name}-kvsecret-{secretName}", new KeyVault.SecretArgs
            {
                SecretName = secretName,
                VaultName = args.KeyVaultName,
                ResourceGroupName = args.KeyVaultResourceGroupName,
                Properties = new KeyVault.Inputs.SecretPropertiesArgs
                {
                    ContentType = "npgsql-connection-string",
                    Value = connString
                }
            }, new CustomResourceOptions { Parent = this });
        }

        ServerId = server.Id;
        Fqdn = server.FullyQualifiedDomainName.Apply(f => f ?? $"{args.ServerName}.postgres.database.azure.com");

        RegisterOutputs(new Dictionary<string, object?>
        {
            ["serverId"] = ServerId,
            ["fqdn"] = Fqdn,
            ["passwordRotationFingerprint"] = PasswordRotationFingerprint
        });
    }

    private static Pg.SkuTier ParseSkuTier(string skuTier) => skuTier.ToUpperInvariant() switch
    {
        "BURSTABLE" => Pg.SkuTier.Burstable,
        "GENERALPURPOSE" => Pg.SkuTier.GeneralPurpose,
        "MEMORYOPTIMIZED" => Pg.SkuTier.MemoryOptimized,
        _ => throw new ArgumentException($"Unsupported PostgreSQL SKU tier '{skuTier}'.", nameof(skuTier))
    };
}
