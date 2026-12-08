using GeoAssets.Deploy.Core.Config;
using Pulumi;
using Helm = Pulumi.Kubernetes.Helm.V3;
using HelmInputs = Pulumi.Kubernetes.Types.Inputs.Helm.V3;
using YamlDotNet.Serialization;

namespace GeoAssets.Deploy.Core.Kubernetes;

public sealed record GeoAssetsReleaseArgs(
    string ReleaseName,
    string ChartPath,
    string Namespace,
    string ImageRepository,
    string ImageTag,
    string? ImageDigest,
    bool HasMigrations,
    string? MigrationsRepository,
    string? MigrationsDigest,
    IReadOnlyList<string> ValuesFilePaths,
    IReadOnlyDictionary<string, object?>? BaseValues = null,
    IReadOnlyDictionary<string, object?>? ExtraValues = null,
    IReadOnlyList<string>? ExtraValuesFilePaths = null,
    Input<string>? WorkloadIdentityClientId = null,
    bool PullAlways = false,
    int TimeoutSeconds = 1800,
    string? Description = null);

/// <summary>
/// Deploys one GeoAssets Helm chart via Helm.V3.Release, preserving pre-install/pre-upgrade EF Core migration hooks
/// while injecting typed image digests and Azure Workload Identity annotations from Pulumi StackReferences.
/// </summary>
public sealed class GeoAssetsReleaseComponent : ComponentResource
{
    public Output<string> ReleaseName { get; }
    public Output<string> Status { get; }

    public GeoAssetsReleaseComponent(
        string name,
        GeoAssetsReleaseArgs args,
        ComponentResourceOptions? options = null)
        : base("geoassets:k8s:HelmRelease", name, options)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (!string.IsNullOrWhiteSpace(args.ImageDigest))
        {
            ConfigValidators.ValidateDigest(args.ImageDigest, args.ReleaseName);
        }

        if (args.HasMigrations && !string.IsNullOrWhiteSpace(args.MigrationsDigest))
        {
            ConfigValidators.ValidateDigest(args.MigrationsDigest, $"{args.ReleaseName}-migrations");
        }

        var mergedValues = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var filePath in args.ValuesFilePaths)
        {
            if (File.Exists(filePath))
            {
                var parsed = ParseYamlFile(filePath);
                DeepMerge(mergedValues, parsed);
            }
        }

        if (args.BaseValues is not null)
        {
            DeepMerge(mergedValues, args.BaseValues);
        }

        if (args.ExtraValuesFilePaths is not null)
        {
            foreach (var filePath in args.ExtraValuesFilePaths)
            {
                if (File.Exists(filePath))
                {
                    DeepMerge(mergedValues, ParseYamlFile(filePath));
                }
            }
        }

        if (args.ExtraValues is not null)
        {
            DeepMerge(mergedValues, args.ExtraValues);
        }

        var imageBlock = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["repository"] = args.ImageRepository,
            ["tag"] = args.ImageTag
        };
        if (!string.IsNullOrWhiteSpace(args.ImageDigest))
        {
            imageBlock["digest"] = args.ImageDigest;
        }

        if (args.PullAlways)
        {
            imageBlock["pullPolicy"] = "Always";
        }

        DeepMerge(mergedValues, new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["image"] = imageBlock
        });

        if (args.HasMigrations)
        {
            var migrationsImage = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["repository"] = args.MigrationsRepository ?? args.ImageRepository,
                ["tag"] = args.ImageTag
            };
            if (!string.IsNullOrWhiteSpace(args.MigrationsDigest))
            {
                migrationsImage["digest"] = args.MigrationsDigest;
            }

            DeepMerge(mergedValues, new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["migrations"] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["image"] = migrationsImage
                }
            });
        }

        var valuesInput = BuildValuesInputMap(mergedValues, args.WorkloadIdentityClientId);

        var release = new Helm.Release($"{name}-release", new HelmInputs.ReleaseArgs
        {
            Name = args.ReleaseName,
            Chart = args.ChartPath,
            Namespace = args.Namespace,
            CreateNamespace = false,
            Values = valuesInput,
            WaitForJobs = true,
            Atomic = false,
            CleanupOnFail = false,
            Timeout = args.TimeoutSeconds,
            MaxHistory = 10,
            Description = args.Description ?? args.ImageTag
        }, new CustomResourceOptions { Parent = this });

        ReleaseName = release.Name;
        Status = release.Status.Apply(s => s?.Status ?? "unknown");

        RegisterOutputs(new Dictionary<string, object?>
        {
            ["releaseName"] = ReleaseName,
            ["status"] = Status
        });
    }

    private static InputMap<object> BuildValuesInputMap(
        Dictionary<string, object?> mergedValues,
        Input<string>? workloadIdentityClientId)
    {
        var inputMap = new InputMap<object>();
        foreach (var (key, value) in mergedValues)
        {
            if (value is not null)
            {
                inputMap[key] = value;
            }
        }

        if (workloadIdentityClientId is not null)
        {
            var existingSa = mergedValues.TryGetValue("serviceAccount", out var saObj) && saObj is Dictionary<string, object?> saDict
                ? new Dictionary<string, object?>(saDict, StringComparer.Ordinal)
                : new Dictionary<string, object?>(StringComparer.Ordinal);

            var existingAnnotations = existingSa.TryGetValue("annotations", out var annObj) && annObj is Dictionary<string, object?> annDict
                ? new Dictionary<string, object?>(annDict, StringComparer.Ordinal)
                : new Dictionary<string, object?>(StringComparer.Ordinal);

            inputMap["serviceAccount"] = workloadIdentityClientId.ToOutput().Apply(clientId =>
            {
                var sa = new Dictionary<string, object?>(existingSa, StringComparer.Ordinal);
                var annotations = new Dictionary<string, object?>(existingAnnotations, StringComparer.Ordinal)
                {
                    ["azure.workload.identity/client-id"] = clientId
                };
                sa["annotations"] = annotations;
                return (object)sa;
            });
        }

        return inputMap;
    }

    public static Dictionary<string, object?> ParseYamlFile(string filePath)
    {
        var content = File.ReadAllText(filePath);
        return ParseYamlString(content);
    }

    public static Dictionary<string, object?> ParseYamlString(string yaml)
    {
        if (string.IsNullOrWhiteSpace(yaml))
        {
            return new Dictionary<string, object?>(StringComparer.Ordinal);
        }

        var deserializer = new DeserializerBuilder().Build();
        var raw = deserializer.Deserialize<object?>(yaml);
        return NormalizeObject(raw) as Dictionary<string, object?>
            ?? new Dictionary<string, object?>(StringComparer.Ordinal);
    }

    private static object? NormalizeObject(object? value) => value switch
    {
        null => null,
        IDictionary<object, object> dict => dict.ToDictionary(
            kv => kv.Key.ToString() ?? string.Empty,
            kv => NormalizeObject(kv.Value),
            StringComparer.Ordinal),
        IList<object> list => list.Select(NormalizeObject).ToList(),
        _ => value
    };

    public static void DeepMerge(Dictionary<string, object?> target, IReadOnlyDictionary<string, object?> source)
    {
        foreach (var (key, value) in source)
        {
            if (value is Dictionary<string, object?> sourceDict
                && target.TryGetValue(key, out var existing)
                && existing is Dictionary<string, object?> targetDict)
            {
                DeepMerge(targetDict, sourceDict);
            }
            else if (value is Dictionary<string, object?> newDict)
            {
                var clone = new Dictionary<string, object?>(StringComparer.Ordinal);
                DeepMerge(clone, newDict);
                target[key] = clone;
            }
            else
            {
                target[key] = value;
            }
        }
    }
}
