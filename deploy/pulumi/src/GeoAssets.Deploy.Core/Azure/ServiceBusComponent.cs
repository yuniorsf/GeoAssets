using GeoAssets.Deploy.Core.Config;
using Pulumi;
using Monitor = Pulumi.AzureNative.Monitor;
using Sb = Pulumi.AzureNative.ServiceBus;

namespace GeoAssets.Deploy.Core.Azure;

public sealed record ServiceBusComponentArgs(
    string NamespaceName,
    string Location,
    Input<string> ResourceGroupName,
    InputList<string> AllowedIpRanges,
    Input<string> ActionGroupId,
    IReadOnlyDictionary<string, string> Tags,
    string TopicName = "geoassets.workflow",
    string MessageTtl = "P14D",
    double ActiveMessagesThreshold = 1000);

public sealed class ServiceBusComponent : ComponentResource
{
    public Output<string> NamespaceId { get; }
    public Output<string> NamespaceName { get; }
    public Output<string> TopicId { get; }
    public Output<string> TopicName { get; }

    public ServiceBusComponent(string name, ServiceBusComponentArgs args, ComponentResourceOptions? options = null)
        : base("geoassets:azure:ServiceBus", name, options)
    {
        ArgumentNullException.ThrowIfNull(args);

        var sbNamespace = new Sb.Namespace($"{name}-sb", new Sb.NamespaceArgs
        {
            NamespaceName = args.NamespaceName,
            Location = args.Location,
            ResourceGroupName = args.ResourceGroupName,
            Sku = new Sb.Inputs.SBSkuArgs
            {
                Name = Sb.SkuName.Standard,
                Tier = Sb.SkuTier.Standard
            },
            MinimumTlsVersion = "1.2",
            DisableLocalAuth = false,
            PublicNetworkAccess = Sb.PublicNetworkAccess.Enabled,
            Tags = NetworkComponent.ToInputMap(args.Tags)
        }, new CustomResourceOptions { Parent = this });

        var ipRules = args.AllowedIpRanges.Apply(ranges =>
            ranges.Select(static cidr => new Sb.Inputs.NWRuleSetIpRulesArgs
            {
                IpMask = cidr,
                Action = Sb.NetworkRuleIPAction.Allow
            }).ToArray());

        _ = new Sb.NamespaceNetworkRuleSet($"{name}-sb-netrules", new Sb.NamespaceNetworkRuleSetArgs
        {
            NamespaceName = sbNamespace.Name,
            ResourceGroupName = args.ResourceGroupName,
            DefaultAction = Sb.DefaultAction.Deny,
            PublicNetworkAccess = Sb.PublicNetworkAccessFlag.Enabled,
            TrustedServiceAccessEnabled = false,
            IpRules = ipRules
        }, new CustomResourceOptions { Parent = this });

        var topic = new Sb.Topic($"{name}-topic", new Sb.TopicArgs
        {
            TopicName = args.TopicName,
            NamespaceName = sbNamespace.Name,
            ResourceGroupName = args.ResourceGroupName,
            DefaultMessageTimeToLive = args.MessageTtl,
            MaxSizeInMegabytes = 5120,
            RequiresDuplicateDetection = false,
            EnableBatchedOperations = true
        }, new CustomResourceOptions { Parent = this });

        CreateMetricAlert(
            $"{name}-alert-active",
            $"alert-{args.NamespaceName}-active",
            args.ResourceGroupName,
            sbNamespace.Id,
            topic.Name,
            args.ActionGroupId,
            "ActiveMessages",
            Monitor.AggregationTypeEnum.Average,
            args.ActiveMessagesThreshold,
            2,
            "Active messages on the workflow topic above the threshold: a consumer is down or too slow.",
            args.Tags);

        CreateMetricAlert(
            $"{name}-alert-dlq",
            $"alert-{args.NamespaceName}-dead_lettered",
            args.ResourceGroupName,
            sbNamespace.Id,
            topic.Name,
            args.ActionGroupId,
            "DeadletteredMessages",
            Monitor.AggregationTypeEnum.Maximum,
            0,
            1,
            "Dead-lettered messages on the workflow topic: a handler keeps failing (see the subscription's DLQ).",
            args.Tags);

        NamespaceId = sbNamespace.Id;
        NamespaceName = sbNamespace.Name;
        TopicId = topic.Id;
        TopicName = topic.Name;

        RegisterOutputs(new Dictionary<string, object?>
        {
            ["namespaceId"] = NamespaceId,
            ["namespaceName"] = NamespaceName,
            ["topicId"] = TopicId,
            ["topicName"] = TopicName
        });
    }

    private void CreateMetricAlert(
        string logicalName,
        string alertName,
        Input<string> resourceGroupName,
        Output<string> namespaceId,
        Output<string> topicName,
        Input<string> actionGroupId,
        string metricName,
        Monitor.AggregationTypeEnum aggregation,
        double threshold,
        int severity,
        string description,
        IReadOnlyDictionary<string, string> tags)
    {
        _ = new Monitor.MetricAlert(logicalName, new Monitor.MetricAlertArgs
        {
            RuleName = alertName,
            ResourceGroupName = resourceGroupName,
            Location = "global",
            Description = description,
            Severity = severity,
            Enabled = true,
            EvaluationFrequency = "PT5M",
            WindowSize = "PT15M",
            Scopes = { namespaceId },
            Criteria = new Monitor.Inputs.MetricAlertSingleResourceMultipleMetricCriteriaArgs
            {
                OdataType = "Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria",
                AllOf =
                {
                    new Monitor.Inputs.MetricCriteriaArgs
                    {
                        CriterionType = "StaticThresholdCriterion",
                        Name = metricName,
                        MetricNamespace = "Microsoft.ServiceBus/namespaces",
                        MetricName = metricName,
                        TimeAggregation = aggregation,
                        Operator = Monitor.Operator.GreaterThan,
                        Threshold = threshold,
                        Dimensions =
                        {
                            new Monitor.Inputs.MetricDimensionArgs
                            {
                                Name = "EntityName",
                                Operator = "Include",
                                Values = { topicName }
                            }
                        }
                    }
                }
            },
            Actions =
            {
                new Monitor.Inputs.MetricAlertActionArgs
                {
                    ActionGroupId = actionGroupId
                }
            },
            Tags = NetworkComponent.ToInputMap(tags)
        }, new CustomResourceOptions { Parent = this });
    }
}
