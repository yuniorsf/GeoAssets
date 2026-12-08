using GeoAssets.Deploy.Core.Kubernetes;
using GeoAssets.Deploy.Workloads;
using Pulumi;

if (args.Length == 3 && args[0] == "--export-values")
{
    var env = args[1].ToLowerInvariant();
    var outDir = args[2];
    Directory.CreateDirectory(outDir);

    var ctx = env switch
    {
        "kind" => HelmEnvironmentContext.ForKind(),
        "staging" => HelmEnvironmentContext.ForStaging(),
        "production" => HelmEnvironmentContext.ForProduction(),
        _ => throw new ArgumentException($"Unknown environment '{env}'. Expected kind, staging, or production.")
    };

    foreach (var (release, values) in HelmValuesBuilders.BuildAll(ctx))
    {
        var yaml = HelmValuesBuilders.SerializeToYaml(values);
        File.WriteAllText(Path.Combine(outDir, $"{release}.yaml"), yaml);
    }

    return 0;
}

return await Deployment.RunAsync<WorkloadsStack>();
