using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Rendering;

namespace GeoAssets.Server.Tiles;

/// <summary>
/// <c>GET /tiles/style.json</c>'s body (XD01-434): a MapLibre style (version 8) for one <see cref="TileLayerSetDescriptor"/>,
/// the one place a map client learns tile URLs — and so their <c>{v}</c> — from.
/// <list type="bullet">
///   <item><b>Sources</b> (TileJSON inline): <see cref="VectorSourceId"/> (<c>type: vector</c>,
///   <c>tiles: [".../tiles/{set}/{v}/{z}/{x}/{y}.mvt"]</c>, <c>promoteId: "id"</c> — the MVT feature id is numeric, a
///   feature's GeoAssets id is its <c>id</c> property) and, when some layer has a raster tier, <see cref="RasterSourceId"/>
///   (<c>type: raster</c>, 256 px <c>.png</c> tiles). <c>minzoom</c> 0; <c>maxzoom</c>
///   <see cref="TileServingOptions.MaxCachedZoom"/>, raised to the first zoom of the highest-starting layer so every layer
///   is in some tile (the client overzooms past it).</item>
///   <item><b>Layers</b>, bottom first: the raster layer (over the zooms some layer is <see cref="TileRenderTier.Raster"/>),
///   then for each asset type (<c>source-layer</c> = its id) its fills, polygon outlines, lines, points (the densest types'
///   first, so sparse equipment is drawn above them — <see cref="DensestPointsFirst"/>, XD01-632) and — at its
///   <see cref="TileRenderTier.Aggregate"/> zooms — its aggregate circles (<see cref="AggregatePaint"/>). Each layer's
///   <c>minzoom</c>/<c>maxzoom</c> is the tier's zoom run (<see cref="ILodPolicy"/> within the type's own zoom range;
///   <c>maxzoom</c> is exclusive in the style spec, so it is the run's last zoom + 1, left out at the top zoom). A type
///   restricted to one geometry gets that geometry's layers only, others all three, each filtered by geometry type.</item>
///   <item><b>Colors</b> are the expression of <see cref="Core.Services.LayerResolver"/> over the properties the vector
///   tiles carry, so a feature is painted as the raster tiles and WMS paint it (<see cref="RenderStyle"/>): the feature's
///   <c>layerId</c> override (any existing layer), else the first of its type's rules by priority whose conditions all hold
///   (a rule whose layer is gone gives the default, as the resolver does), else the type's default layer, else its color.
///   Ordering conditions compare numbers only, as the resolver does (a non-numeric attribute never matches; MapLibre's
///   string-to-number reads hexadecimal too, the resolver does not). Paint follows <c>SkiaFeaturePainter</c>: 5 px points,
///   2 px lines, polygons filled at 35 % with a 1.5 px outline — except that a type's points grow with zoom from its first
///   vector zoom (<see cref="PointRadiusStops"/>, XD01-631), where the painter keeps 5 px.</item>
///   <item><c>metadata</c>: <c>geoassets:layerSet</c> and <c>geoassets:version</c> (the <c>{v}</c> in every URL).</item>
///   <item><b>Keyed sources</b> (XD01-459, additive — with none the style is exactly the above): each deployment-wide
///   <see cref="PublishedTileSource"/> is one more source, <see cref="KeyedSourceId"/> (<c>tiles:
///   [".../tiles/sources/{id}/{its v}/{z}/{x}/{y}.mvt|.png"]</c>, its own <c>minzoom</c>/<c>maxzoom</c> and, when known,
///   <c>bounds</c>), drawn below every layer above: a raster's one raster layer, then for each MVT layer of a vector one
///   a fill (polygons), a line (lines and polygon outlines) and a circle (points) layer in <see cref="RenderStyle.DefaultColor"/>
///   — rasters first, each kind in the order the sources are given.</item>
/// </list>
/// No <c>glyphs</c>/<c>sprite</c>: no layer draws text or icons.
/// </summary>
public static class TileStyleDocument
{
    public const string VectorSourceId = "geoassets";

    public const string RasterSourceId = "geoassets-raster";

    public const string RasterLayerId = "geoassets-raster";

    /// <summary>The prefix of a keyed source's id in the style (XD01-459).</summary>
    public const string KeyedSourcePrefix = "geoassets-source-";

    /// <summary>The feature property MapLibre promotes to the feature id.</summary>
    public const string PromotedId = "id";

    private const double FillOpacity = 0.35;
    private const double OutlineWidth = 1.5;
    private const double LineWidth = 2;
    private const double PointRadius = 5;
    private const double PointOpacity = 0.78;
    private const double PointStrokeWidth = 1.5;

    /// <summary>
    /// A type's point radius by zoom past its first vector zoom (XD01-631): a (zooms after it, radius px) stop each. A type's
    /// vector tier starts where its calibrated density first fits a tile, the densest zoom it is drawn at, so its points
    /// start small and reach <see cref="PointRadius"/> three zooms later — a dense network's poles stay apart at street
    /// level, a sparse type (vector from z0) is full size from z3.
    /// </summary>
    public static IReadOnlyList<(int ZoomsAfterFirst, double Radius)> PointRadiusStops { get; } = [(0, 2), (1, 3), (3, PointRadius), (5, 6)];

    /// <summary>A type's point outline width by zoom past its first vector zoom, as <see cref="PointRadiusStops"/> (XD01-631).</summary>
    public static IReadOnlyList<(int ZoomsAfterFirst, double Width)> PointStrokeWidthStops { get; } = [(0, 0.5), (3, PointStrokeWidth)];

    /// <summary>
    /// An aggregate cell's width on screen: a 512 px vector tile over the provider's 64 × 64 aggregate grid
    /// (<c>PostgresVectorTileSource.AggregateGridSize</c>).
    /// </summary>
    public const double AggregateCellPixels = 8;

    /// <summary>The widest an aggregate circle is drawn: half a cell, so neighbouring cells' circles at most touch (XD01-629).</summary>
    public const double AggregateMaxRadius = AggregateCellPixels / 2;

    public const double AggregateMinRadius = 1.5;
    public const double AggregateMinOpacity = 0.25;
    public const double AggregateMaxOpacity = 0.9;

    /// <summary>The zoom at which a cell of <see cref="AggregateSparseCount"/> features is drawn faintest and one of <see cref="AggregateDenseCount"/> strongest.</summary>
    public const int AggregateReferenceZoom = 12;

    public const double AggregateSparseCount = 1;
    public const double AggregateDenseCount = 64;

    /// <summary>The zooms the density ramp is given at; MapLibre interpolates between them.</summary>
    public static IReadOnlyList<int> AggregateRampZooms { get; } = [0, 6, 12, 18];

    private static readonly string[] PolygonTypes = ["Polygon", "MultiPolygon"];
    private static readonly string[] LineTypes = ["LineString", "MultiLineString"];
    private static readonly string[] PointTypes = ["Point", "MultiPoint"];

    /// <summary>
    /// The style of <paramref name="layerSet"/> at <c>{v}</c> = <paramref name="version"/>, its tile URLs under
    /// <paramref name="baseUrl"/> (no trailing slash), over the deployment-wide <paramref name="keyedSources"/> (none by default).
    /// </summary>
    public static JsonObject Build(
        TileLayerSetDescriptor layerSet, string version, string baseUrl, int maxCachedZoom, IReadOnlyList<PublishedTileSource>? keyedSources = null)
    {
        ArgumentNullException.ThrowIfNull(layerSet);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(baseUrl);

        var types = layerSet.AssetTypes.Select(t => (Type: t, Runs: TierRuns.Of(layerSet, t))).ToList();
        var vectorRuns = types.SelectMany(t => new[] { t.Runs.Vector, t.Runs.Aggregate }).OfType<ZoomRun>().ToList();
        var rasterRuns = types.Select(t => t.Runs.Raster).OfType<ZoomRun>().ToList();
        var template = $"{baseUrl}/tiles/{layerSet.Id}/{version}/{{z}}/{{x}}/{{y}}";

        var sources = new JsonObject();
        var layers = new JsonArray();
        if (vectorRuns.Count > 0)
            sources[VectorSourceId] = Source("vector", template + ".mvt", SourceMaxZoom(vectorRuns, maxCachedZoom));

        if (rasterRuns.Count > 0)
        {
            var source = Source("raster", template + ".png", SourceMaxZoom(rasterRuns, maxCachedZoom));
            source.Remove("promoteId");
            source["tileSize"] = 256;
            sources[RasterSourceId] = source;

            var raster = new ZoomRun(rasterRuns.Min(r => r.Min), rasterRuns.Max(r => r.Max));
            layers.Add(Zoomed(new JsonObject { ["id"] = RasterLayerId, ["type"] = "raster", ["source"] = RasterSourceId }, raster));
        }

        var byKind = new List<JsonObject>[5];
        for (var kind = 0; kind < byKind.Length; kind++) byKind[kind] = [];
        foreach (var (type, runs) in types)
            AddTypeLayers(byKind, layerSet, type, runs);

        byKind[3] = DensestPointsFirst(byKind[3]);

        foreach (var layer in byKind.SelectMany(kind => kind))
            layers.Add(layer);

        if (keyedSources is { Count: > 0 })
            layers = WithKeyedSources(sources, layers, keyedSources, baseUrl);

        return new JsonObject
        {
            ["version"] = 8,
            ["name"] = "GeoAssets",
            ["metadata"] = new JsonObject
            {
                ["geoassets:layerSet"] = layerSet.Id,
                ["geoassets:version"] = version,
            },
            ["sources"] = sources,
            ["layers"] = layers,
        };
    }

    /// <summary>The style id of the keyed source <paramref name="id"/> of <paramref name="format"/>: e.g. <c>geoassets-source-png-ortho</c>.</summary>
    public static string KeyedSourceId(string id, TileFormat format) => $"{KeyedSourcePrefix}{format.FileExtension()}-{id}";

    /// <summary>Adds <paramref name="keyedSources"/> to <paramref name="sources"/>, and their layers below <paramref name="layers"/>.</summary>
    private static JsonArray WithKeyedSources(JsonObject sources, JsonArray layers, IReadOnlyList<PublishedTileSource> keyedSources, string baseUrl)
    {
        var below = new JsonArray();
        foreach (var keyed in keyedSources.OrderBy(k => k.Format == TileFormat.Png ? 0 : 1))
        {
            var sourceId = KeyedSourceId(keyed.Id, keyed.Format);
            var described = keyed.Description;
            var source = new JsonObject
            {
                ["type"] = keyed.Format == TileFormat.Png ? "raster" : "vector",
                ["tiles"] = new JsonArray($"{baseUrl}/tiles/{TileEndpointExtensions.SourcesSegment}/{keyed.Id}/{described.Version}/{{z}}/{{x}}/{{y}}.{keyed.Format.FileExtension()}"),
                ["scheme"] = "xyz",
                ["minzoom"] = described.MinZoom,
                ["maxzoom"] = described.MaxZoom,
            };
            if (described.Bounds is { } b) source["bounds"] = new JsonArray(b.MinLon, b.MinLat, b.MaxLon, b.MaxLat);
            if (keyed.Format == TileFormat.Png) source["tileSize"] = 256;
            sources[sourceId] = source;

            if (keyed.Format == TileFormat.Png)
            {
                below.Add(new JsonObject { ["id"] = sourceId, ["type"] = "raster", ["source"] = sourceId });
                continue;
            }

            foreach (var layer in described.LayerIds)
            {
                below.Add(KeyedVectorLayer($"{sourceId}-{layer}-fill", "fill", sourceId, layer, PolygonTypes, new JsonObject
                {
                    ["fill-color"] = RenderStyle.DefaultColor,
                    ["fill-opacity"] = FillOpacity,
                }));
                below.Add(KeyedVectorLayer($"{sourceId}-{layer}-line", "line", sourceId, layer, [.. LineTypes, .. PolygonTypes], new JsonObject
                {
                    ["line-color"] = RenderStyle.DefaultColor,
                    ["line-width"] = OutlineWidth,
                }));
                below.Add(KeyedVectorLayer($"{sourceId}-{layer}-point", "circle", sourceId, layer, PointTypes, new JsonObject
                {
                    ["circle-radius"] = PointRadius,
                    ["circle-color"] = RenderStyle.DefaultColor,
                    ["circle-opacity"] = PointOpacity,
                }));
            }
        }

        foreach (var layer in layers.ToList())
        {
            layers.Remove(layer);
            below.Add(layer);
        }

        return below;
    }

    private static JsonObject KeyedVectorLayer(string id, string kind, string source, string sourceLayer, string[] geometryTypes, JsonObject paint) => new()
    {
        ["id"] = id,
        ["type"] = kind,
        ["source"] = source,
        ["source-layer"] = sourceLayer,
        ["filter"] = new JsonArray("in", new JsonArray("geometry-type"), new JsonArray("literal", new JsonArray([.. geometryTypes.Select(t => JsonValue.Create(t))]))),
        ["paint"] = paint,
    };

    private static JsonObject Source(string type, string tiles, int maxZoom) => new()
    {
        ["type"] = type,
        ["tiles"] = new JsonArray(tiles),
        ["scheme"] = "xyz",
        ["minzoom"] = TileAddress.MinZoom,
        ["maxzoom"] = maxZoom,
        ["promoteId"] = PromotedId,
    };

    /// <summary>The style layers of <paramref name="type"/>, into <paramref name="byKind"/>: fills, outlines, lines, points, aggregates.</summary>
    private static void AddTypeLayers(List<JsonObject>[] byKind, TileLayerSetDescriptor layerSet, AssetType type, TierRuns runs)
    {
        var layerId = TileLayerSetDescriptor.LayerIdOf(type);
        if (runs.Vector is { } vector)
        {
            var color = ColorExpression(layerSet, type);
            if (Draws(type, GeometryType.Polygon))
            {
                byKind[0].Add(VectorLayer($"{layerId}-fill", "fill", layerId, vector, PolygonTypes, new JsonObject
                {
                    ["fill-color"] = color.DeepClone(),
                    ["fill-opacity"] = FillOpacity,
                }));
                byKind[1].Add(VectorLayer($"{layerId}-outline", "line", layerId, vector, PolygonTypes, new JsonObject
                {
                    ["line-color"] = color.DeepClone(),
                    ["line-width"] = OutlineWidth,
                }));
            }

            if (Draws(type, GeometryType.LineString))
            {
                var line = VectorLayer($"{layerId}-line", "line", layerId, vector, LineTypes, new JsonObject
                {
                    ["line-color"] = color.DeepClone(),
                    ["line-width"] = LineWidth,
                });
                line["layout"] = new JsonObject { ["line-cap"] = "round", ["line-join"] = "round" };
                byKind[2].Add(line);
            }

            if (Draws(type, GeometryType.Point))
            {
                byKind[3].Add(VectorLayer($"{layerId}-point", "circle", layerId, vector, PointTypes, new JsonObject
                {
                    ["circle-radius"] = PointRadiusFrom(vector.Min),
                    ["circle-color"] = color.DeepClone(),
                    ["circle-opacity"] = PointOpacity,
                    ["circle-stroke-color"] = color.DeepClone(),
                    ["circle-stroke-width"] = PointStrokeWidthFrom(vector.Min),
                }));
            }
        }

        if (runs.Aggregate is { } aggregate)
            byKind[4].Add(AggregateLayer(layerId, DefaultColor(layerSet, type), aggregate));
    }

    /// <summary>
    /// The types' point layers in draw order (XD01-632): the densest first — a later layer is drawn above — by each type's
    /// first vector zoom (its <c>minzoom</c>, none = 0), descending, ties in catalog order. A type's vector tier starts
    /// where its calibrated density first fits a tile, so a dense network's poles are drawn below its sparse equipment
    /// (switches, breakers, capacitor banks), which they would otherwise hide. A Project's <c>sortOrder</c> still reorders
    /// them on the map (<c>tileLayerOrder</c>); the legend, which can't see these zooms, keeps provider order for ties.
    /// </summary>
    private static List<JsonObject> DensestPointsFirst(List<JsonObject> pointLayers) =>
        [.. pointLayers.OrderByDescending(layer => layer["minzoom"]?.GetValue<int>() ?? 0)];

    /// <summary>The <c>circle-radius</c> of a type whose vector tier starts at <paramref name="firstZoom"/> (<see cref="PointRadiusStops"/>).</summary>
    public static JsonArray PointRadiusFrom(int firstZoom) => ZoomCurve(firstZoom, PointRadiusStops);

    /// <summary>The <c>circle-stroke-width</c> of a type whose vector tier starts at <paramref name="firstZoom"/> (<see cref="PointStrokeWidthStops"/>).</summary>
    public static JsonArray PointStrokeWidthFrom(int firstZoom) => ZoomCurve(firstZoom, PointStrokeWidthStops);

    /// <summary><c>["interpolate", ["linear"], ["zoom"], firstZoom + z₀, v₀, …]</c>: linear between the stops, clamped outside.</summary>
    private static JsonArray ZoomCurve(int firstZoom, IReadOnlyList<(int ZoomsAfterFirst, double Value)> stops)
    {
        var curve = new JsonArray("interpolate", new JsonArray("linear"), new JsonArray("zoom"));
        foreach (var (zoomsAfterFirst, value) in stops)
        {
            curve.Add(firstZoom + zoomsAfterFirst);
            curve.Add(value);
        }

        return curve;
    }

    private static JsonObject AggregateLayer(string layerId, string color, ZoomRun run) =>
        Zoomed(new JsonObject
        {
            ["id"] = $"{layerId}-aggregate",
            ["type"] = "circle",
            ["source"] = VectorSourceId,
            ["source-layer"] = layerId,
            ["filter"] = new JsonArray("has", "count"),
            ["paint"] = AggregatePaint(color),
        }, run);

    /// <summary>
    /// An aggregate layer's paint (XD01-629): one circle per cell, no wider than <see cref="AggregateMaxRadius"/> and without
    /// an outline, so a dense catalog's cells stay apart instead of merging into one mass. A cell's density sets both its
    /// radius (<see cref="AggregateMinRadius"/> to <see cref="AggregateMaxRadius"/>) and its opacity
    /// (<see cref="AggregateMinOpacity"/> to <see cref="AggregateMaxOpacity"/>), on a log scale of its <c>count</c>: at
    /// <see cref="AggregateReferenceZoom"/> from <see cref="AggregateSparseCount"/> to <see cref="AggregateDenseCount"/>
    /// features, both bounds doubling with each zoom out (a cell covers four times the area, and a network fills it about
    /// twice as densely), so a state-wide view still tells dense areas from sparse ones. The stroke color stays for a
    /// Project's color override.
    /// </summary>
    public static JsonObject AggregatePaint(string color) => new()
    {
        ["circle-radius"] = DensityRamp(AggregateMinRadius, AggregateMaxRadius),
        ["circle-color"] = color,
        ["circle-opacity"] = DensityRamp(AggregateMinOpacity, AggregateMaxOpacity),
        ["circle-stroke-color"] = color,
        ["circle-stroke-width"] = 0,
    };

    /// <summary>
    /// <paramref name="sparse"/> for a cell of <see cref="AggregateSparseCount"/> features at
    /// <see cref="AggregateReferenceZoom"/>, <paramref name="dense"/> for <see cref="AggregateDenseCount"/>, linear in
    /// <c>ln(count)</c> between them (clamped outside), both counts doubled per zoom below the reference zoom (halved above).
    /// </summary>
    private static JsonArray DensityRamp(double sparse, double dense)
    {
        var byZoom = new JsonArray("interpolate", new JsonArray("linear"), new JsonArray("zoom"));
        foreach (var zoom in AggregateRampZooms)
        {
            var scale = Math.Pow(2, AggregateReferenceZoom - zoom);
            byZoom.Add(zoom);
            byZoom.Add(new JsonArray(
                "interpolate", new JsonArray("linear"), new JsonArray("ln", new JsonArray("max", 1, new JsonArray("get", "count"))),
                Math.Round(Math.Log(AggregateSparseCount * scale), 4), sparse,
                Math.Round(Math.Log(AggregateDenseCount * scale), 4), dense));
        }

        return byZoom;
    }

    /// <summary>
    /// The paint color of <paramref name="type"/>'s features: <see cref="Core.Services.LayerResolver"/> as a MapLibre
    /// expression (or a plain color when nothing varies).
    /// </summary>
    internal static JsonNode ColorExpression(TileLayerSetDescriptor layerSet, AssetType type)
    {
        var fallback = DefaultColor(layerSet, type);
        var rules = layerSet.Rules[type.Id];

        JsonNode byRule = fallback;
        if (rules.Count > 0)
        {
            var cases = new JsonArray("case");
            foreach (var rule in rules)
            {
                cases.Add(RuleCondition(rule));
                cases.Add(layerSet.Layers.FirstOrDefault(l => l.Id == rule.LayerId) is { } layer ? ColorOf(layer.Color) : fallback);
            }

            cases.Add(fallback);
            byRule = cases;
        }

        if (layerSet.Layers.Count == 0) return byRule;

        var match = new JsonArray("match", new JsonArray("to-string", new JsonArray("get", "layerId")));
        foreach (var layer in layerSet.Layers)
        {
            match.Add(layer.Id.ToString("D", CultureInfo.InvariantCulture));
            match.Add(ColorOf(layer.Color));
        }

        match.Add(byRule);
        return match;
    }

    /// <summary>The color of a <paramref name="type"/> feature no override or rule styles: its default layer's, else its own.</summary>
    internal static string DefaultColor(TileLayerSetDescriptor layerSet, AssetType type) =>
        type.DefaultLayerId is { } id && layerSet.Layers.FirstOrDefault(l => l.Id == id) is { } layer
            ? ColorOf(layer.Color)
            : ColorOf(type.Color);

    private static JsonNode RuleCondition(LayerRule rule) => rule.Conditions.Count switch
    {
        0 => true,
        1 => Condition(rule.Conditions[0]),
        _ => new JsonArray([JsonValue.Create("all"), .. rule.Conditions.Select(Condition)]),
    };

    private static JsonNode Condition(LayerRuleCondition condition)
    {
        var attribute = condition.Attribute;
        return condition.Operator switch
        {
            LayerRuleOperator.Equals => new JsonArray("==", Get(attribute), condition.Value),
            LayerRuleOperator.NotEquals => new JsonArray("all", new JsonArray("has", attribute), new JsonArray("!=", Get(attribute), condition.Value)),
            LayerRuleOperator.GreaterThanOrEqual => Numeric(attribute, ">=", condition.Value),
            LayerRuleOperator.LessThanOrEqual => Numeric(attribute, "<=", condition.Value),
            _ => false,
        };
    }

    /// <summary>
    /// <paramref name="attribute"/> compared with the number <paramref name="value"/> — only when the attribute is a
    /// number: <c>to-number</c> with two different fallbacks agrees only for a convertible value. A condition whose own
    /// value is not a finite number never matches.
    /// </summary>
    private static JsonNode Numeric(string attribute, string comparison, string value)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
            return false;

        return new JsonArray(
            "all",
            new JsonArray("has", attribute),
            new JsonArray("!=", Get(attribute), ""),
            new JsonArray("==", new JsonArray("to-number", Get(attribute), 0), new JsonArray("to-number", Get(attribute), 1)),
            new JsonArray(comparison, new JsonArray("to-number", Get(attribute), 0), number));
    }

    private static JsonArray Get(string attribute) => new("get", attribute);

    private static string ColorOf(string? color) => string.IsNullOrWhiteSpace(color) ? RenderStyle.DefaultColor : color;

    private static bool Draws(AssetType type, GeometryType geometry) =>
        type.AllowedGeometryType is not { } allowed || allowed == GeometryType.Raw || allowed == geometry;

    private static JsonObject VectorLayer(string id, string kind, string sourceLayer, ZoomRun run, string[] geometryTypes, JsonObject paint) =>
        Zoomed(new JsonObject
        {
            ["id"] = id,
            ["type"] = kind,
            ["source"] = VectorSourceId,
            ["source-layer"] = sourceLayer,
            ["filter"] = new JsonArray(
                "all",
                new JsonArray("!", new JsonArray("has", "count")),
                new JsonArray("in", new JsonArray("geometry-type"), new JsonArray("literal", new JsonArray([.. geometryTypes.Select(t => JsonValue.Create(t))])))),
            ["paint"] = paint,
        }, run);

    private static JsonObject Zoomed(JsonObject layer, ZoomRun run)
    {
        if (run.Min > TileAddress.MinZoom) layer["minzoom"] = run.Min;
        if (run.Max < TileAddress.MaxZoom) layer["maxzoom"] = run.Max + 1;
        return layer;
    }

    private static int SourceMaxZoom(List<ZoomRun> runs, int maxCachedZoom) =>
        Math.Min(TileAddress.MaxZoom, Math.Max(maxCachedZoom, runs.Max(r => r.Min)));

    /// <summary>The zooms <c>Min</c>…<c>Max</c> (inclusive) of one tier.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ZoomRun(int Min, int Max);

    /// <summary>The zoom run of each tier of one asset type (tiers are monotonic in zoom, so each is one run).</summary>
    private sealed record TierRuns(ZoomRun? Aggregate, ZoomRun? Raster, ZoomRun? Vector)
    {
        public static TierRuns Of(TileLayerSetDescriptor layerSet, AssetType type)
        {
            ZoomRun? aggregate = null, raster = null, vector = null;
            for (var zoom = TileAddress.MinZoom; zoom <= TileAddress.MaxZoom; zoom++)
            {
                switch (layerSet.TierOf(type, zoom))
                {
                    case TileRenderTier.Aggregate: aggregate = Extend(aggregate, zoom); break;
                    case TileRenderTier.Raster: raster = Extend(raster, zoom); break;
                    case TileRenderTier.Vector: vector = Extend(vector, zoom); break;
                    default: break;
                }
            }

            return new TierRuns(aggregate, raster, vector);
        }

        private static ZoomRun Extend(ZoomRun? run, int zoom) => run is { } r ? r with { Max = zoom } : new ZoomRun(zoom, zoom);
    }
}
