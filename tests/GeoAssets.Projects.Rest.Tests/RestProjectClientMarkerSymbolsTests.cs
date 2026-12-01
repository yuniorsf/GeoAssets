using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.MarkerOutlines;
using GeoAssets.Core.Models;
using Xunit;

namespace GeoAssets.Projects.Rest.Tests;

/// <summary>
/// XD01-511 — the Project's marker shape library over <see cref="RestProjectClient"/>: a layer scope update sends the
/// library and the overrides naming its shapes (camelCase, <c>custom</c>, anchor by name), and a Project read back keeps
/// them identical; a v2-shaped answer (no library) reads as an empty one.
/// </summary>
public class RestProjectClientMarkerSymbolsTests
{
    private static readonly JsonSerializerOptions CamelCase = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly Guid Recloser = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");

    private static RestProjectClient Sut(FakeHttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://test/") });

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static ProjectLayerScope Scope() => new()
    {
        Overrides =
        [
            new ProjectLayerOverride
            {
                TenantDomain = "cemar.local", LayerId = Guid.NewGuid(), Visible = true,
                Style = new ProjectStyleOverride { MarkerShape = MarkerShape.Custom, MarkerSymbolId = Recloser },
            },
        ],
        MarkerSymbols =
        [
            ProjectMarkerSymbols.Create(Recloser, "Recloser", SvgPathOutline.Parse("M 0 0 H 10 V 10 H 0 Z M 3 3 H 7 V 7 H 3 Z"), MarkerSymbolAnchor.Bottom),
        ],
    };

    [Fact]
    public async Task UpdateLayerScopeAsync_SendsTheLibraryAndItsUses()
    {
        var id = Guid.NewGuid();
        var scope = Scope();
        var handler = new FakeHttpMessageHandler(_ =>
            Json(JsonSerializer.Serialize(new Project { Id = id, Kind = ProjectKind.General, LayerScope = scope }, CamelCase)));

        var updated = await Sut(handler).UpdateLayerScopeAsync(id, scope);
        var body = await handler.Requests.Single().Content!.ReadAsStringAsync();

        body.Should().Contain("\"markerSymbols\":[{").And.Contain("\"markerShape\":\"custom\"")
            .And.Contain($"\"markerSymbolId\":\"{Recloser}\"").And.Contain("\"anchor\":\"bottom\"")
            .And.Contain($"\"version\":\"{scope.MarkerSymbols[0].Version}\"");
        JsonSerializer.Deserialize<ProjectLayerScope>(body, CamelCase).Should().BeEquivalentTo(scope, o => o.WithStrictOrdering());
        updated.LayerScope.Should().BeEquivalentTo(scope, o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task GetByIdAsync_AnAnswerWithoutALibrary_ReadsAnEmptyOne()
    {
        var id = Guid.NewGuid();
        var handler = new FakeHttpMessageHandler(_ =>
            Json($$"""{"id":"{{id}}","kind":0,"schemaVersion":3,"layerScope":{"overrides":[],"markerSymbols":null} }"""));

        var project = await Sut(handler).GetByIdAsync(id);

        project!.LayerScope!.MarkerSymbols.Should().NotBeNull().And.BeEmpty();
    }
}
