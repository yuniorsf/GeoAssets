using GeoAssets.Ingestion.Sources;
using FluentAssertions;
using GeoAssets.Core.Models;
using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Tests.Fakes;
using Xunit;

namespace GeoAssets.Ingestion.Tests.Pipeline;

public sealed class ImportPipelineNodeConnectivityTests
{
    private static PipelineScenario NewScenario(bool proximity = true)
    {
        var scenario = new PipelineScenario();
        scenario.Layers[0] = scenario.Layers[0] with { CollectsNodes = true, MatchEndpointsByProximity = proximity };
        scenario.Layers[1] = scenario.Layers[1] with { CollectsNodes = true };
        return scenario;
    }

    private static GeoFeature Feature(PipelineScenario scenario, string id) =>
        scenario.Sink.Features.Single(f => string.Equals(f.Id, id, StringComparison.Ordinal));

    private static string DeviceId(long id) =>
        DeterministicFeatureId.For(new SourceKey(TestData.ProfileId, TestData.DeviceNamespace, id.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    private static ElementReference Keyed(ReferenceRole role, long pole, string? node = null, int? localNode = null) =>
        new(role, TestData.PoleNamespace, pole.ToString(System.Globalization.CultureInfo.InvariantCulture), localNode, NodeKey: node);

    private static ElementReference Snapped(ReferenceRole role, double x, double y, string? node) =>
        new(role, TestData.PoleNamespace, null, SnapPoint: TestData.Point(x, y), NodeKey: node);

    private static (PipelineScenario Scenario, LayerFileSet Lines, LayerFileSet Poles) WithTwoPoles(bool proximity = true)
    {
        var scenario = NewScenario(proximity);
        var poles = scenario.AddLayer("POLES");
        scenario.AddPole(poles, 100, 0, 0);
        scenario.AddPole(poles, 101, 100, 0);
        return (scenario, scenario.AddLayer("LINES"), poles);
    }

    private static void AddDevice(PipelineScenario scenario, LayerFileSet layer, long id, params ElementReference[] references) =>
        scenario.AddElement(
            layer,
            scope => TestData.Element(
                new SourceKey(TestData.ProfileId, TestData.DeviceNamespace, id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ElementKind.Device,
                "Device",
                TestData.Point(0, 0),
                scope,
                references: references),
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["ID"] = id });

    [Fact]
    public async Task Run_SharedNode_ResolvesASnapOnlyTerminalToTheKeyedStructure()
    {
        var (scenario, lines, _) = WithTwoPoles();
        scenario.AddSegment(lines, 1, TestData.Line((0, 0), (100, 0)), [Keyed(ReferenceRole.Start, 100, "N1"), Keyed(ReferenceRole.End, 101, "N2")]);
        scenario.AddSegment(lines, 2, TestData.Line((100, 0), (200, 0)), [Snapped(ReferenceRole.Start, 5000, 5000, "N2")]);

        var report = await scenario.RunAsync(cancellationToken: CancellationToken.None);

        var edge = Feature(scenario, PipelineScenario.SegmentId(2)).Topology.Single();
        edge.TargetId.Should().Be(TestData.PoleId(101));
        edge.Kind.Should().Be("connected-to");
        edge.Metadata["resolution"].Should().Be("node");
        edge.Metadata["node"].Should().Be("N2");
        edge.Metadata["terminal"].Should().Be("1");
        edge.Metadata.Should().NotContainKey("distance");
        report.ReferencesByMethod["node"].Should().Be(1);
        report.IssueCounts.Should().NotContainKey(ImportIssueCodes.DanglingNode);
        report.UnresolvedReferences.Should().Be(0);
    }

    [Fact]
    public async Task Run_KeyResolvedTerminalWithANodeKey_RecordsThePacAsTheEdgeNode()
    {
        var (scenario, lines, _) = WithTwoPoles();
        scenario.AddSegment(lines, 1, TestData.Line((0, 0), (100, 0)), [Keyed(ReferenceRole.Start, 100, "PAC-9"), Keyed(ReferenceRole.End, 101, "PAC-8")]);

        var report = await scenario.RunAsync(cancellationToken: CancellationToken.None);

        var edges = Feature(scenario, PipelineScenario.SegmentId(1)).Topology;
        edges.Should().OnlyContain(e => string.Equals(e.Metadata["resolution"], "key", StringComparison.Ordinal));
        edges.Single(e => string.Equals(e.Metadata["terminal"], "1", StringComparison.Ordinal)).Metadata["node"].Should().Be("PAC-9");
        edges.Single(e => string.Equals(e.Metadata["terminal"], "2", StringComparison.Ordinal)).Metadata["node"].Should().Be("PAC-8");
        report.ReferencesByMethod["key"].Should().Be(2);
        report.ReferencesByMethod["node"].Should().Be(0);
    }

    [Fact]
    public async Task Run_LocalNodeWithoutANodeKey_KeepsTheLocalNodeAsTheEdgeNode()
    {
        var (scenario, lines, _) = WithTwoPoles();
        scenario.AddSegment(lines, 1, TestData.Line((0, 0), (100, 0)), [Keyed(ReferenceRole.Start, 100, localNode: 3)]);

        await scenario.RunAsync(cancellationToken: CancellationToken.None);

        Feature(scenario, PipelineScenario.SegmentId(1)).Topology.Single().Metadata["node"].Should().Be("3");
    }

    [Fact]
    public async Task Run_NodeTerminals_CountsEveryReferenceCarryingANodeKey()
    {
        var (scenario, lines, _) = WithTwoPoles();
        scenario.AddSegment(lines, 1, TestData.Line((0, 0), (100, 0)), [Keyed(ReferenceRole.Start, 100, "N1"), Keyed(ReferenceRole.End, 101, "N2")]);
        scenario.AddSegment(lines, 2, TestData.Line((0, 0), (100, 0)), [Keyed(ReferenceRole.Start, 100), Keyed(ReferenceRole.End, 101, "N2")]);

        var report = await scenario.RunAsync(cancellationToken: CancellationToken.None);

        report.NodeTerminals.Should().Be(3);
    }

    [Fact]
    public async Task Run_NodeKeysAbsent_NodeTerminalsIsZeroAndSnapStillResolves()
    {
        var (scenario, lines, _) = WithTwoPoles();
        scenario.AddSegment(lines, 1, TestData.Line((0, 0), (100, 0)), [Snapped(ReferenceRole.Start, 0.4, 0, null)]);

        var report = await scenario.RunAsync(cancellationToken: CancellationToken.None);

        report.NodeTerminals.Should().Be(0);
        report.ReferencesByMethod["snap"].Should().Be(1);
        Feature(scenario, PipelineScenario.SegmentId(1)).Topology.Single().Metadata["resolution"].Should().Be("snap");
    }

    [Fact]
    public async Task Run_DanglingNode_WarnsOncePerNodeAndStillConnects()
    {
        var (scenario, lines, _) = WithTwoPoles();
        scenario.AddSegment(lines, 1, TestData.Line((0, 0), (100, 0)), [Snapped(ReferenceRole.Start, 0, 0, "N1"), Snapped(ReferenceRole.End, 100, 0, "N2")]);
        scenario.AddSegment(lines, 2, TestData.Line((100, 0), (200, 0)), [Snapped(ReferenceRole.Start, 100, 0, "N2")]);

        var report = await scenario.RunAsync(cancellationToken: CancellationToken.None);

        report.IssueCounts[ImportIssueCodes.DanglingNode].Should().Be(1);
        report.IssueSamples.Single(i => string.Equals(i.Code, ImportIssueCodes.DanglingNode, StringComparison.Ordinal)).Severity.Should().Be(IssueSeverity.Warning);
        Feature(scenario, PipelineScenario.SegmentId(1)).Topology.Should().HaveCount(2);
    }

    [Fact]
    public async Task Run_NodeWithMoreThanTwoOwners_RaisesNoDanglingIssue()
    {
        var (scenario, lines, _) = WithTwoPoles();
        scenario.AddSegment(lines, 1, TestData.Line((0, 0), (100, 0)), [Keyed(ReferenceRole.End, 101, "N2")]);
        scenario.AddSegment(lines, 2, TestData.Line((100, 0), (200, 0)), [Keyed(ReferenceRole.Start, 101, "N2")]);
        scenario.AddSegment(lines, 3, TestData.Line((100, 0), (300, 0)), [Keyed(ReferenceRole.Start, 101, "N2")]);

        var report = await scenario.RunAsync(cancellationToken: CancellationToken.None);

        report.IssueCounts.Should().NotContainKey(ImportIssueCodes.DanglingNode);
        report.IssueCounts.Should().NotContainKey(ImportIssueCodes.AmbiguousNode);
    }

    [Fact]
    public async Task Run_AmbiguousNode_WarnsOnceAndTerminalsFallBackToSnap()
    {
        var (scenario, lines, _) = WithTwoPoles();
        scenario.AddSegment(lines, 1, TestData.Line((0, 0), (50, 0)), [Snapped(ReferenceRole.Start, 0.3, 0, "N1")]);
        scenario.AddSegment(lines, 2, TestData.Line((100, 0), (50, 0)), [Snapped(ReferenceRole.Start, 100.2, 0, "N1")]);

        var report = await scenario.RunAsync(cancellationToken: CancellationToken.None);

        report.IssueCounts[ImportIssueCodes.AmbiguousNode].Should().Be(1);
        report.ReferencesByMethod["node"].Should().Be(0);
        report.ReferencesByMethod["snap"].Should().Be(2);
        Feature(scenario, PipelineScenario.SegmentId(1)).Topology.Single().TargetId.Should().Be(TestData.PoleId(100));
        Feature(scenario, PipelineScenario.SegmentId(2)).Topology.Single().TargetId.Should().Be(TestData.PoleId(101));
    }

    [Fact]
    public async Task Run_UnanchoredNode_FallsThroughToSnapAndLeavesFarTerminalsUnresolved()
    {
        var (scenario, lines, _) = WithTwoPoles();
        scenario.AddSegment(lines, 1, TestData.Line((0, 0), (50, 0)), [Snapped(ReferenceRole.Start, 9000, 9000, "N1")]);
        scenario.AddSegment(lines, 2, TestData.Line((0, 0), (50, 0)), [Snapped(ReferenceRole.Start, 0.2, 0, "N9")]);

        var report = await scenario.RunAsync(cancellationToken: CancellationToken.None);

        report.UnresolvedReferences.Should().Be(1);
        report.ReferencesByMethod["node"].Should().Be(1);
    }

    [Fact]
    public async Task Run_TransformerFeedsALowVoltageSegment_ByKey()
    {
        var scenario = NewScenario();
        var devices = scenario.AddLayer("DEVICES");
        AddDevice(scenario, devices, 7);
        scenario.AddSegment(
            scenario.AddLayer("LINES"),
            1,
            TestData.Line((0, 0), (50, 0)),
            [new ElementReference(ReferenceRole.FedBy, TestData.DeviceNamespace, "7")]);

        var report = await scenario.RunAsync(cancellationToken: CancellationToken.None);

        var edge = Feature(scenario, DeviceId(7)).Topology.Single();
        edge.Kind.Should().Be("feeds");
        edge.TargetId.Should().Be(PipelineScenario.SegmentId(1));
        edge.Metadata["resolution"].Should().Be("key");
        report.UnresolvedReferences.Should().Be(0);
    }

    [Fact]
    public async Task Run_StartAndEndOnTheSameTargetAndNodeKey_IsASelfLoop()
    {
        var (scenario, lines, _) = WithTwoPoles();
        scenario.AddSegment(lines, 1, TestData.Line((0, 0), (0, 1)), [Keyed(ReferenceRole.Start, 100, "N1"), Keyed(ReferenceRole.End, 100, "N1")]);

        var report = await scenario.RunAsync(cancellationToken: CancellationToken.None);

        report.IssueCounts[ImportIssueCodes.SelfLoop].Should().Be(1);
    }

    [Fact]
    public async Task Run_StartAndEndOnTheSameTargetButDifferentNodeKeys_IsNotASelfLoop()
    {
        var (scenario, lines, _) = WithTwoPoles();
        scenario.AddSegment(lines, 1, TestData.Line((0, 0), (0, 1)), [Keyed(ReferenceRole.Start, 100, "N1"), Keyed(ReferenceRole.End, 100, "N2")]);

        var report = await scenario.RunAsync(cancellationToken: CancellationToken.None);

        report.IssueCounts.Should().NotContainKey(ImportIssueCodes.SelfLoop);
    }

    [Fact]
    public async Task Run_ProximityMatching_UsesTheNearerEndOfTheLine()
    {
        var (scenario, lines, _) = WithTwoPoles();
        scenario.AddSegment(lines, 1, TestData.Line((100, 0), (0, 0)), [Keyed(ReferenceRole.Start, 100), Keyed(ReferenceRole.End, 101)]);

        var report = await scenario.RunAsync(cancellationToken: CancellationToken.None);

        report.IssueCounts.Should().NotContainKey(ImportIssueCodes.EndpointDistance);
    }

    [Fact]
    public async Task Run_WithoutProximityMatching_AReversedLineIsReported()
    {
        var (scenario, lines, _) = WithTwoPoles(proximity: false);
        scenario.AddSegment(lines, 1, TestData.Line((100, 0), (0, 0)), [Keyed(ReferenceRole.Start, 100), Keyed(ReferenceRole.End, 101)]);

        var report = await scenario.RunAsync(cancellationToken: CancellationToken.None);

        report.IssueCounts[ImportIssueCodes.EndpointDistance].Should().Be(2);
    }

    [Fact]
    public async Task Run_ProximityMatching_StillReportsALineFarFromBothEnds()
    {
        var (scenario, lines, _) = WithTwoPoles();
        scenario.AddSegment(lines, 1, TestData.Line((0, 500), (100, 500)), [Keyed(ReferenceRole.Start, 100)]);

        var report = await scenario.RunAsync(cancellationToken: CancellationToken.None);

        report.IssueCounts[ImportIssueCodes.EndpointDistance].Should().Be(1);
    }
}
