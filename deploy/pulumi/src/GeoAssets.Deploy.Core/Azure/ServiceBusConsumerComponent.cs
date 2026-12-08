using GeoAssets.Deploy.Core.Config;
using Pulumi;
using KeyVault = Pulumi.AzureNative.KeyVault;
using Sb = Pulumi.AzureNative.ServiceBus;

namespace GeoAssets.Deploy.Core.Azure;

public sealed record ServiceBusConsumerComponentArgs(
    string ConsumerName,
    Input<string> ResourceGroupName,
    Input<string> NamespaceName,
    Input<string> TopicName,
    IReadOnlyDictionary<string, ServiceBusSubscriptionSpec> Subscriptions,
    Input<string> KeyVaultName,
    Input<string> KeyVaultResourceGroupName,
    string SecretName,
    int MaxDeliveryCount = 10,
    string LockDuration = "PT1M");

public sealed class ServiceBusConsumerComponent : ComponentResource
{
    public Output<string> AuthorizationRuleId { get; }

    public ServiceBusConsumerComponent(string name, ServiceBusConsumerComponentArgs args, ComponentResourceOptions? options = null)
        : base("geoassets:azure:ServiceBusConsumer", name, options)
    {
        ArgumentNullException.ThrowIfNull(args);

        var authRule = new Sb.TopicAuthorizationRule($"{name}-rule", new Sb.TopicAuthorizationRuleArgs
        {
            AuthorizationRuleName = args.ConsumerName,
            ResourceGroupName = args.ResourceGroupName,
            NamespaceName = args.NamespaceName,
            TopicName = args.TopicName,
            Rights =
            {
                Sb.AccessRights.Listen,
                Sb.AccessRights.Send
            }
        }, new CustomResourceOptions { Parent = this });

        foreach (var (subName, subSpec) in args.Subscriptions)
        {
            var subscription = new Sb.Subscription($"{name}-sub-{subName}", new Sb.SubscriptionArgs
            {
                SubscriptionName = subName,
                ResourceGroupName = args.ResourceGroupName,
                NamespaceName = args.NamespaceName,
                TopicName = args.TopicName,
                MaxDeliveryCount = args.MaxDeliveryCount,
                LockDuration = args.LockDuration,
                DeadLetteringOnMessageExpiration = true,
                DeadLetteringOnFilterEvaluationExceptions = true,
                RequiresSession = false
            }, new CustomResourceOptions { Parent = this });

            // azure-native PUT on "$Default" overwrites Azure's default TrueFilter directly (no azapi workaround needed).
            var correlationFilter = new Sb.Inputs.CorrelationFilterArgs
            {
                Label = subSpec.Label
            };

            if (subSpec.Properties is { Count: > 0 })
            {
                var props = new InputMap<string>();
                foreach (var (key, value) in subSpec.Properties)
                {
                    props[key] = value;
                }

                correlationFilter.Properties = props;
            }

            _ = new Sb.Rule($"{name}-rule-{subName}", new Sb.RuleArgs
            {
                RuleName = "$Default",
                ResourceGroupName = args.ResourceGroupName,
                NamespaceName = args.NamespaceName,
                TopicName = args.TopicName,
                SubscriptionName = subscription.Name,
                FilterType = Sb.FilterType.CorrelationFilter,
                CorrelationFilter = correlationFilter
            }, new CustomResourceOptions { Parent = this });
        }

        var keys = Sb.ListTopicKeys.Invoke(new Sb.ListTopicKeysInvokeArgs
        {
            AuthorizationRuleName = authRule.Name,
            NamespaceName = args.NamespaceName,
            ResourceGroupName = args.ResourceGroupName,
            TopicName = args.TopicName
        });

        var connectionString = Output.CreateSecret(keys.Apply(k => k.PrimaryConnectionString ?? string.Empty));

        _ = new KeyVault.Secret($"{name}-kvsecret", new KeyVault.SecretArgs
        {
            SecretName = args.SecretName,
            VaultName = args.KeyVaultName,
            ResourceGroupName = args.KeyVaultResourceGroupName,
            Properties = new KeyVault.Inputs.SecretPropertiesArgs
            {
                ContentType = "servicebus-connection-string",
                Value = connectionString
            }
        }, new CustomResourceOptions { Parent = this });

        AuthorizationRuleId = authRule.Id;

        RegisterOutputs(new Dictionary<string, object?>
        {
            ["authorizationRuleId"] = AuthorizationRuleId
        });
    }
}
