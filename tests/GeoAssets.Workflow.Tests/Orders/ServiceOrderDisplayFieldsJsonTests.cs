using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Services;
using GeoAssets.Workflow.Orders;
using GeoAssets.Workflow.SlaGuard;
using Xunit;

namespace GeoAssets.Workflow.Tests.Orders;

/// <summary>
/// XD01-682: the display fields of <see cref="ServiceOrder"/>, <see cref="OrderDispatch"/>, <see cref="OrderActionLog"/> and
/// <see cref="SlaBreachEvent"/> travel with the JSON the routes and clients use, and a payload from before them — without the
/// fields — still reads, as nulls.
/// </summary>
public sealed class ServiceOrderDisplayFieldsJsonTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly DateTime At = new(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Coelba = new("c0c0c0c0-0000-4000-8000-000000000682");

    public static TheoryData<string> OptionSets => new() { "geojson", "web" };

    private static JsonSerializerOptions Options(string name) => string.Equals(name, "web", StringComparison.Ordinal) ? Web : GeoJsonSerializer.Options;

    private static ServiceOrder Named()
    {
        var order = new ServiceOrder
        {
            Id = "o-1",
            Title = "Poste caído",
            CreatedBy = "a0a0a0a0-0000-4000-8000-000000000682",
            AssignedTo = "e0e0e0e0-0000-4000-8000-000000000682",
            OrganizationId = Coelba,
            CreatedAt = At,
            CreatedByName = "Ada Lovelace",
            AssignedToName = "Eve Field",
            OrganizationName = "COELBA",
        };
        order.Dispatches.Add(new OrderDispatch("e0e0e0e0-0000-4000-8000-000000000682", DispatchTargetType.User, "a0a0a0a0-0000-4000-8000-000000000682", At)
        {
            TargetDisplayName = "Eve Field",
            DispatchedByName = "Ada Lovelace",
        });
        order.ActionLog.Add(new OrderActionLog(OrderAction.Dispatch, "a0a0a0a0-0000-4000-8000-000000000682", At) { PerformedByName = "Ada Lovelace" });
        return order;
    }

    [Theory]
    [MemberData(nameof(OptionSets))]
    public void AServiceOrdersDisplayFields_RoundTrip(string options)
    {
        var json = JsonSerializer.Serialize(Named(), Options(options));

        var back = JsonSerializer.Deserialize<ServiceOrder>(json, Options(options))!;

        back.CreatedByName.Should().Be("Ada Lovelace");
        back.AssignedToName.Should().Be("Eve Field");
        back.OrganizationName.Should().Be("COELBA");
        back.Dispatches.Should().ContainSingle().Which.Should().Match<OrderDispatch>(d => d.TargetDisplayName == "Eve Field" && d.DispatchedByName == "Ada Lovelace");
        back.ActionLog.Should().ContainSingle().Which.PerformedByName.Should().Be("Ada Lovelace");
    }

    [Fact]
    public void TheDisplayFields_AreWrittenInCamelCase()
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(Named(), Web));
        var root = document.RootElement;

        root.GetProperty("createdByName").GetString().Should().Be("Ada Lovelace");
        root.GetProperty("assignedToName").GetString().Should().Be("Eve Field");
        root.GetProperty("organizationName").GetString().Should().Be("COELBA");
        root.GetProperty("dispatches")[0].GetProperty("targetDisplayName").GetString().Should().Be("Eve Field");
        root.GetProperty("dispatches")[0].GetProperty("dispatchedByName").GetString().Should().Be("Ada Lovelace");
        root.GetProperty("actionLog")[0].GetProperty("performedByName").GetString().Should().Be("Ada Lovelace");
    }

    [Theory]
    [MemberData(nameof(OptionSets))]
    public void APayloadFromBeforeTheDisplayFields_StillReads_AsNulls(string options)
    {
        const string json = """
            {
              "id": "o-1", "title": "Poste caído", "orderTypeId": "pole-survey", "status": "Draft",
              "createdBy": "a0a0a0a0-0000-4000-8000-000000000682", "assignedTo": null,
              "organizationId": "c0c0c0c0-0000-4000-8000-000000000682", "createdAt": "2026-12-14T09:00:00Z",
              "dispatches": [ { "targetId": "crew-7", "targetType": 1, "dispatchedBy": "a0a0a0a0-0000-4000-8000-000000000682", "dispatchedAt": "2026-12-14T09:00:00Z" } ],
              "actionLog": [ { "action": 5, "performedBy": "bss-webhook", "performedAt": "2026-12-14T09:00:00Z" } ]
            }
            """;

        var order = JsonSerializer.Deserialize<ServiceOrder>(json, Options(options))!;

        order.Id.Should().Be("o-1");
        order.CreatedByName.Should().BeNull();
        order.AssignedToName.Should().BeNull();
        order.OrganizationName.Should().BeNull();
        order.Dispatches.Should().ContainSingle().Which.Should().Match<OrderDispatch>(d => d.TargetDisplayName == null && d.DispatchedByName == null);
        order.ActionLog.Should().ContainSingle().Which.PerformedByName.Should().BeNull();
    }

    [Fact]
    public void AnOrderWithoutNames_IsWrittenWithoutThem_UnderTheGeoJsonOptions()
    {
        var json = JsonSerializer.Serialize(new ServiceOrder { Id = "o-1", CreatedAt = At }, GeoJsonSerializer.Options);

        json.Should().NotContain("createdByName").And.NotContain("organizationName").And.NotContain("assignedToName");
    }

    [Fact]
    public void AServiceOrderSeenThroughItsInterface_AnswersItsDisplayFields()
    {
        IServiceOrder order = new ServiceOrder { Id = "o-1", CreatedByName = "Ada", OrganizationName = "COELBA" };

        order.CreatedByName.Should().Be("Ada");
        order.OrganizationName.Should().Be("COELBA");
        order.AssignedToName.Should().BeNull();
    }

    [Theory]
    [MemberData(nameof(OptionSets))]
    public void ASlaBreachsDisplayFields_RoundTrip_AndAnOlderBreachReadsAsNulls(string options)
    {
        var breach = new SlaBreachEvent("o-1", "EmergencyRestoration", "Urban", new DateTimeOffset(At), new DateTimeOffset(At.AddHours(1)))
        {
            OrderTitle = "Poste caído",
            OrganizationName = "COELBA",
        };

        var back = JsonSerializer.Deserialize<SlaBreachEvent>(JsonSerializer.Serialize(breach, Options(options)), Options(options))!;
        var older = JsonSerializer.Deserialize<SlaBreachEvent>(
            """{ "orderId": "o-1", "serviceCategory": "EmergencyRestoration", "territorialSetting": "Urban", "deadline": "2026-12-14T09:00:00+00:00", "detectedAt": "2026-12-14T10:00:00+00:00" }""",
            Options(options))!;

        back.OrderTitle.Should().Be("Poste caído");
        back.OrganizationName.Should().Be("COELBA");
        older.OrderId.Should().Be("o-1");
        older.OrderTitle.Should().BeNull();
        older.OrganizationName.Should().BeNull();
    }
}
