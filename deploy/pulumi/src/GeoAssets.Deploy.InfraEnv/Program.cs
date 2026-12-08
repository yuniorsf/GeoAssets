using GeoAssets.Deploy.InfraEnv;
using Pulumi;

return await Deployment.RunAsync<InfraEnvStack>();
