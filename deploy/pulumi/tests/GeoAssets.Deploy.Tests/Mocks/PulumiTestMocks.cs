using System.Collections.Concurrent;
using System.Collections.Immutable;
using Pulumi;
using Pulumi.Testing;

namespace GeoAssets.Deploy.Tests.Mocks;

public sealed class PulumiTestMocks : IMocks
{
    public ConcurrentBag<MockResourceArgs> CapturedResources { get; } = [];

    public Task<(string? id, object state)> NewResourceAsync(MockResourceArgs args)
    {
        CapturedResources.Add(args);
        var outputs = ImmutableDictionary.CreateBuilder<string, object>();
        foreach (var (key, value) in args.Inputs)
        {
            outputs[key] = value;
        }

        if (!outputs.ContainsKey("name"))
        {
            var resolvedName = TryGetInputString(args.Inputs,
                "databaseName",
                "configurationName",
                "vaultName",
                "topicName",
                "namespaceName",
                "subscriptionName",
                "ruleName",
                "agentPoolName",
                "serverName",
                "applicationGatewayName",
                "policyName",
                "virtualNetworkName",
                "subnetName",
                "resourceName",
                "resourceGroupName") ?? args.Name;

            if (resolvedName is not null)
            {
                outputs["name"] = resolvedName;
            }
        }

        switch (args.Type)
        {
            case "azure-native:managedidentity:UserAssignedIdentity":
                outputs["clientId"] = $"client-id-{args.Name}";
                outputs["principalId"] = $"principal-id-{args.Name}";
                break;

            case "azure-native:network:PublicIPAddress":
                outputs["ipAddress"] = "20.226.10.10";
                break;

            case "azure-native:containerservice:ManagedCluster":
                outputs["oidcIssuerProfile"] = ImmutableDictionary<string, object>.Empty
                    .Add("enabled", true)
                    .Add("issuerURL", $"https://brazilsouth.oic.prod-aks.azure.com/tenant/{args.Name}/");
                outputs["identityProfile"] = ImmutableDictionary<string, object>.Empty
                    .Add("kubeletidentity", ImmutableDictionary<string, object>.Empty
                        .Add("objectId", $"kubelet-oid-{args.Name}"));
                break;

            case "azure-native:dbforpostgresql:Server":
                outputs["fullyQualifiedDomainName"] = $"{args.Name}.postgres.database.azure.com";
                break;

            case "azure-native:keyvault:Vault":
                var vaultName = args.Inputs.TryGetValue("vaultName", out var vn) ? vn?.ToString() : args.Name;
                if (outputs.TryGetValue("properties", out var propsObj) && propsObj is ImmutableDictionary<string, object> props)
                {
                    outputs["properties"] = props.SetItem("vaultUri", $"https://{vaultName}.vault.azure.net/");
                }
                else
                {
                    outputs["properties"] = ImmutableDictionary<string, object>.Empty
                        .Add("vaultUri", $"https://{vaultName}.vault.azure.net/");
                }

                outputs["name"] = vaultName ?? args.Name ?? "mock-vault";
                break;

            case "random:index/randomPassword:RandomPassword":
                outputs["result"] = "MockStrongPassword1234567890AbCdEfGhIjKl";
                break;

            case "kubernetes:helm.sh/v3:Release":
                outputs["status"] = ImmutableDictionary<string, object>.Empty.Add("status", "deployed");
                break;
        }

        var id = string.IsNullOrEmpty(args.Id)
            ? $"/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/rg-mock/providers/{args.Type}/{args.Name}"
            : args.Id;
        return Task.FromResult<(string?, object)>((id, outputs.ToImmutable()));
    }

    private static string? TryGetInputString(ImmutableDictionary<string, object> inputs, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (inputs.TryGetValue(key, out var val) && val is string s && !string.IsNullOrWhiteSpace(s))
            {
                return s;
            }
        }

        return null;
    }

    public Task<object> CallAsync(MockCallArgs args)
    {
        return args.Token switch
        {
            "azure-native:servicebus:listTopicKeys" => Task.FromResult<object>(
                ImmutableDictionary<string, object>.Empty
                    .Add("primaryConnectionString", "Endpoint=sb://sb-mock.servicebus.windows.net/;SharedAccessKeyName=mock;SharedAccessKey=mockkey=;EntityPath=geoassets.workflow")),
            "azure-native:authorization:getClientConfig" => Task.FromResult<object>(
                ImmutableDictionary<string, object>.Empty
                    .Add("subscriptionId", "00000000-0000-0000-0000-000000000001")
                    .Add("tenantId", "00000000-0000-0000-0000-000000000002")),
            _ => Task.FromResult<object>(ImmutableDictionary<string, object>.Empty)
        };
    }
}

public static class PulumiTestExtensions
{
    public static Task<T> GetValueAsync<T>(this Output<T> output)
    {
        var tcs = new TaskCompletionSource<T>();
        output.Apply(v =>
        {
            tcs.TrySetResult(v);
            return v;
        });
        return tcs.Task;
    }

    public static Task<ImmutableArray<Resource>> RunStackAsync<TStack>(PulumiTestMocks? mocks = null)
        where TStack : Stack, new()
    {
        return Deployment.TestAsync<TStack>(
            mocks ?? new PulumiTestMocks(),
            new TestOptions { IsPreview = false });
    }
}
