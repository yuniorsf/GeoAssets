using System.Text.Json;
using FluentAssertions;
using GeoAssets.Tools.NetworkImport.Tests.Support;
using Xunit;

namespace GeoAssets.Tools.NetworkImport.Tests;

public sealed class BdgdProfileCommandTests
{
    [Fact]
    public async Task Inventory_BdgdProfile_ListsTheGdbLayersAndExitsZero()
    {
        using var delivery = new BdgdDelivery();
        using var output = new TempDirectory();

        var result = await CliRunner.RunAsync("inventory", "--root", delivery.Root, "--profile", "bdgd", "--out", output.Path);

        result.ExitCode.Should().Be(0, result.Output);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(output.File("inventory.json")));
        document.RootElement.GetProperty("profileId").GetString().Should().Be("bdgd");
        var layers = document.RootElement.GetProperty("layers").EnumerateArray().Select(l => l.GetProperty("layer").GetString()).ToArray();
        layers.Should().Contain(["PONNOT", "SSDMT", "SSDBT", "UNSEMT", "UNTRMT"]);
    }

    [Fact]
    public async Task Plan_BdgdProfile_WritesFeaturesAndAReportAndExitsZero()
    {
        using var delivery = new BdgdDelivery();
        using var output = new TempDirectory();

        var result = await CliRunner.RunAsync(
            "plan", "--root", delivery.Root, "--profile", "bdgd", "--scope-prefix", "coelba", "--out", output.Path);

        result.ExitCode.Should().Be(0, result.Output);
        (await File.ReadAllLinesAsync(output.File("features.ndjson"))).Count(l => l.Length > 0).Should().BeGreaterThan(0);
        File.Exists(output.File("report.json")).Should().BeTrue();
    }
}
