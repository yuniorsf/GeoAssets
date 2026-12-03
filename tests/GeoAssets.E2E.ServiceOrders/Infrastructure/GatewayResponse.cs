using System.Net;
using System.Text.Json.Nodes;

namespace GeoAssets.E2E.ServiceOrders.Infrastructure;

/// <summary>One answer of the gateway, kept whole so a failed assertion shows what came back.</summary>
internal sealed record GatewayResponse(string Method, Uri Uri, HttpStatusCode Status, string Body)
{
    /// <summary>The body as JSON; null when empty or not JSON.</summary>
    public JsonNode? Json
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Body)) return null;
            try
            {
                return JsonNode.Parse(Body);
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>The problem's stable <c>code</c> (application/problem+json), when the body has one.</summary>
    public string? ProblemCode => Json is JsonObject problem ? problem["code"]?.GetValue<string>() : null;

    public override string ToString() => $"{Method} {Uri} → {(int)Status} {Body}";
}
