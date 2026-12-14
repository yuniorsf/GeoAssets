using System.Text.Json;
using GeoAssets.Workflow.Orders;

namespace GeoAssets.Workflow.Hosting;

/// <summary>XD01-678: the Order Type routes of <see cref="ServiceOrdersRestApiExtensions.MapServiceOrdersApi"/> and their helpers.</summary>
public static partial class ServiceOrdersRestApiExtensions
{
    // ── Order Types ──────────────────────────────────────────────────────────

    private static void MapOrderTypesApi(IEndpointRouteBuilder routes, string prefix, JsonSerializerOptions opts)
    {
        // XD01-378: the clients register no vertical's order types of their own; they read every
        // type here, the code-registered ones (OrderTypeRegistry) included.
        routes.MapGet($"{prefix}/order-types", async (IOrderTypeRepository repo, OrderTypeRegistry registry) =>
            Results.Json(await AllOrderTypesAsync(repo, registry).ConfigureAwait(false), opts));

        routes.MapGet($"{prefix}/order-types/{{id}}", async (string id, IOrderTypeRepository repo, OrderTypeRegistry registry) =>
        {
            var orderType = await repo.GetByIdAsync(id).ConfigureAwait(false) ?? registry.Find(id);
            return orderType is null ? Results.NotFound() : Results.Json(orderType, opts);
        });

        routes.MapPost($"{prefix}/order-types", async (HttpRequest req, IOrderTypeRepository repo) =>
        {
            var (orderType, unreadable) = await ReadOrderTypeAsync(req, opts).ConfigureAwait(false);
            if (orderType is null) return unreadable!;
            if (OrderTypeProblem(orderType) is { } problem) return problem;
            await repo.AddAsync(orderType).ConfigureAwait(false);
            await repo.SaveChangesAsync().ConfigureAwait(false);
            return Results.Created(new Uri($"{prefix}/order-types/{orderType.Id}", UriKind.Relative), null);
        });

        routes.MapPut($"{prefix}/order-types/{{id}}", async (string id, HttpRequest req, IOrderTypeRepository repo) =>
        {
            var (orderType, unreadable) = await ReadOrderTypeAsync(req, opts).ConfigureAwait(false);
            if (orderType is null) return unreadable!;
            if (!string.Equals(orderType.Id, id, StringComparison.Ordinal)) return Results.BadRequest("Route id does not match body id.");
            if (OrderTypeProblem(orderType) is { } problem) return problem;
            if (await repo.GetByIdAsync(id).ConfigureAwait(false) is null) return Results.NotFound();

            await repo.UpdateAsync(orderType).ConfigureAwait(false);
            await repo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        });

        routes.MapDelete($"{prefix}/order-types/{{id}}", async (string id, IOrderTypeRepository repo) =>
        {
            await repo.DeleteAsync(id).ConfigureAwait(false);
            await repo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        });

        // Pre-validates a candidate OrderType.AttributesSchemaJson document via the same
        // JsonSchema.Net machinery ServiceOrderAttributeValidator already uses to validate
        // order attributes against a stored schema (XD01-205) — lets a client admin check
        // their own dialect form (e.g. Coelba's DIS-NOR-068) before it's ever persisted,
        // with zero code deploy.
        routes.MapPost($"{prefix}/order-types/validate-schema", async (HttpRequest req) =>
        {
            using var reader = new StreamReader(req.Body);
            var schemaJson = await reader.ReadToEndAsync().ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(schemaJson))
                return Results.BadRequest(new { valid = false, errors = EmptySchemaBodyError });

            var errors = ServiceOrderAttributeValidator.ValidateSchemaDocument(schemaJson);
            return errors.Count == 0
                ? Results.Ok(new { valid = true })
                : Results.BadRequest(new { valid = false, errors });
        });
    }

    /// <summary>
    /// The code-registered order types of <paramref name="registry"/> merged with the persisted ones
    /// of <paramref name="repository"/>: a persisted type replaces the registered one with the same id
    /// (compared as the registry compares ids), ordered by id (ordinal).
    /// </summary>
    private static async Task<IReadOnlyList<OrderType>> AllOrderTypesAsync(IOrderTypeRepository repository, OrderTypeRegistry registry)
    {
        var merged = registry.All.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var persisted in await repository.GetAllAsync().ConfigureAwait(false))
            merged[persisted.Id] = persisted;

        return [.. merged.Values.OrderBy(t => t.Id, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Rejects an order type whose <see cref="OrderType.RecipientAccess"/> is not one of the
    /// enumeration's values (XD01-333), whose <see cref="OrderType.RecipientActions"/> name an
    /// action outside <see cref="OrderAction"/> (XD01-336), or whose <see cref="OrderType.TargetPolicy"/> breaks its
    /// own invariants, before it is stored: <see cref="OrderTypeRegistry"/> validates the same
    /// policy when it loads order types at startup, so a stored invalid policy would stop the host
    /// from starting. Returns null when the type can be stored.
    /// </summary>
    /// <summary>The order type in the request body, or the 400 that answers a body that is not one.</summary>
    private static async Task<(OrderType? OrderType, IResult? Problem)> ReadOrderTypeAsync(HttpRequest req, JsonSerializerOptions opts)
    {
        try
        {
            var orderType = await JsonSerializer.DeserializeAsync<OrderType>(req.Body, opts).ConfigureAwait(false);
            return orderType is null ? (null, Results.BadRequest("Invalid order type.")) : (orderType, null);
        }
        catch (JsonException ex) when (ex.Path?.StartsWith("$.recipientActions", StringComparison.OrdinalIgnoreCase) == true)
        {
            // XD01-366: an order action that is neither a code nor a historical number is refused while reading
            // (OrderActionJsonConverter) — answered as the check below answered an undefined enumeration value.
            return (null, Results.BadRequest(new { errors = UndefinedRecipientActionError }));
        }
    }

    private static IResult? OrderTypeProblem(OrderType orderType)
    {
        if (!Enum.IsDefined(orderType.RecipientAccess))
        {
            return Results.BadRequest(new
            {
                orderTypeId = orderType.Id,
                errors = new[] { $"recipientAccess must be one of {string.Join(", ", Enum.GetValues<OrderRecipientAccess>().Select(a => $"{(int)a} ({a})"))}." },
            });
        }

        if (orderType.RecipientActions.Any(action => action.IsEmpty))
        {
            return Results.BadRequest(new
            {
                orderTypeId = orderType.Id,
                errors = UndefinedRecipientActionError,
            });
        }

        try
        {
            orderType.TargetPolicy?.Validate(orderType.Id);
            return null;
        }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(new { orderTypeId = orderType.Id, errors = new[] { ex.Message } });
        }
    }
}
