using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace GeoAssets.Workflow.Messaging.Kafka.Tests;

/// <summary>
/// What the repository provisions for the consumer's dead letters (XD01-585): the isolated test stack creates the
/// dead-letter topic the consumer resolves, with the topic's partitions, and the alert rules of
/// <c>deploy/otel/alerts/kafka-dead-letter-alerts.yaml</c> query the counter the consumer really publishes, by its outcomes.
/// </summary>
public sealed partial class KafkaDeadLetterProvisioningTests
{
    private const string AlertsFile = "deploy/otel/alerts/kafka-dead-letter-alerts.yaml";

    private static readonly string PrometheusName = KafkaConsumerMetrics.DeadLettersName.Replace('.', '_') + "_total";

    [Fact]
    public void TheTestStack_CreatesTheResolvedDeadLetterTopic_WithTheTopicsPartitions()
    {
        var compose = RepositoryFile("deploy/docker-compose.test.yaml");
        var topic = new KafkaConsumerOptions { TopicName = "geoassets.workflow" };
        var partitions = TopicCreation().Matches(compose).ToDictionary(m => m.Groups["topic"].Value, m => m.Groups["partitions"].Value, StringComparer.Ordinal);

        partitions.Should().ContainKey(topic.TopicName);
        partitions.Should().ContainKey(topic.ResolveDeadLetterTopicName())
            .WhoseValue.Should().Be(partitions[topic.TopicName], "the dead-letter topic takes whatever the topic carries");
    }

    [Theory]
    [InlineData("GeoAssetsKafkaMessageDeadLettered", KafkaConsumerMetrics.Published, KafkaConsumerMetrics.Failed, "warning")]
    [InlineData("GeoAssetsKafkaDeadLetterPublishFailed", KafkaConsumerMetrics.Failed, KafkaConsumerMetrics.Published, "critical")]
    public void EachOutcome_HasARule_OnTheCounterTheConsumerEmits(string alert, string outcome, string otherOutcome, string severity)
    {
        var rule = RuleBlock(alert);

        rule.Should().Contain($"increase({PrometheusName}{{outcome=\"{outcome}\"}}[15m])");
        rule.Should().Contain($"{PrometheusName}{{outcome=\"{outcome}\"}} offset 15m", "the first dead letter of a process is a new series (XD01-604)");
        rule.Should().Contain("sum by (job, messaging_destination_name, messaging_consumer_group_name)");
        rule.Should().Contain("severity: " + severity);
        rule.Should().NotContain($"outcome=\"{otherOutcome}\"");
    }

    [Fact]
    public void TheRuleFile_DocumentsTheInstrumentItTranslates()
    {
        var text = RepositoryFile(AlertsFile);

        text.Should().Contain(KafkaConsumerMetrics.DeadLettersName + "{outcome, messaging.destination.name, messaging.consumer.group.name, error.type}");
        text.Split("- alert: ").Skip(1).Should().HaveCount(2).And.OnlyContain(rule => rule.Contains(PrometheusName, StringComparison.Ordinal));
    }

    private static string RuleBlock(string alertName)
    {
        var text = RepositoryFile(AlertsFile);
        var start = text.IndexOf("- alert: " + alertName, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, "the rule {0} is declared", alertName);
        var next = text.IndexOf("- alert: ", start + 1, StringComparison.Ordinal);
        return next < 0 ? text[start..] : text[start..next];
    }

    private static string RepositoryFile(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
                return File.ReadAllText(Path.Combine(directory.FullName, relativePath));
        }

        throw new InvalidOperationException($"No GeoAssets.sln above {AppContext.BaseDirectory}.");
    }

    [GeneratedRegex(@"rpk topic create (?<topic>[\w.-]+) --partitions (?<partitions>\d+)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TopicCreation();
}
