using System.Text.Json;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Services.LayerLegend;
using GeoAssets.Shared.Services.LayerStyle;
using Microsoft.AspNetCore.Components.Web;

namespace GeoAssets.Shared.Components.Layers;

public partial class AssetTypeManager
{
    // The interactive legend (XD01-504) is the default view. The Types tab (asset types and their catalog rules) and the
    // Styles tab (the catalog's layers) stay: they create and delete catalog entries, which the style drawer (XD01-506) —
    // a Project's overrides of existing ones — does not.
    private string _activeTab = "legend";
    private Guid? _expandedTypeId;

    // The style drawer (XD01-506) open on this legend item; null = closed.
    private LayerLegendItemKey? _drawerKey;
    private LayerStyleDrawerTab _drawerTab;

    private bool _addingNew;
    private string _newTypeName = string.Empty;
    private string _newTypeColor = "#89b4fa";
    private GeometryType? _newTypeAllowedGeometry;
    private Guid? _newTypeDefaultLayerId;
    private MarkerShape? _newTypeMarkerShape;   // XD01-509: null = a circle
    private string _newTypeIconUrl = string.Empty;
    private bool _newTypeIconTint;   // XD01-510: off = untinted
    private string _newTypeAttributesSchemaJson = string.Empty;
    private string? _newTypeSchemaError;
    private string _newTypeMinZoom = string.Empty;
    private string _newTypeMaxZoom = string.Empty;
    private AssetTypeZoomRangeInputResult? _newTypeZoomProblem;
    private IReadOnlyList<string> _newTypeRoles = [];
    private string _newTypeRoleText = string.Empty;
    private AssetTypeRolesInputResult? _newTypeRoleProblem;

    // Room for several roles typed at once, separated by commas or spaces.
    private const int RoleTextMaxLength = AssetTypeRoles.MaxCount * (AssetTypeRoles.MaxLength + 1);

    // The user's layer toggles live in MapLayerDisplayService, not here: this panel is closed and
    // reopened freely, and the map keeps a switched-off type hidden across re-renders (XD01-311).
    private bool IsVisible(AssetType type) => LayerDisplay.IsVisible(MapContext.MapDivId, type.Id.ToString());

    private void ShowLegendTab() => _activeTab = "legend";
    private void ShowTypesTab() => _activeTab = "types";
    private void ShowStylesTab() => _activeTab = "styles";
    private void ShowShapesTab() => _activeTab = "shapes";

    /// <summary>
    /// The legend's "Configure style…" (XD01-506): opens the style drawer on the item — its asset type as the item's tenant
    /// serves it, on the Symbology tab (a class row on the Classification tab).
    /// </summary>
    private void OpenStyleDrawer(LayerLegendItemKey key) => OpenDrawer(key, LayerStyleDrawerTab.Symbology);

    /// <summary>The legend's "Classify by attribute…" (XD01-506): the style drawer on its Classification tab.</summary>
    private void OpenClassificationDrawer(LayerLegendItemKey key) => OpenDrawer(key, LayerStyleDrawerTab.Classification);

    private void OpenDrawer(LayerLegendItemKey key, LayerStyleDrawerTab tab)
    {
        _drawerKey = key;
        _drawerTab = tab;
    }

    private void CloseStyleDrawer() => _drawerKey = null;

    private Task ToggleLayer(AssetType type, bool visible) =>
        LayerDisplay.SetVisibleAsync(MapContext.MapDivId, type.Id.ToString(), visible);

    private string ZoomRangeLabel(AssetType type) =>
        L.GetString(
            AssetTypeZoomRangeInput.SummaryKey(type.MinZoom, type.MaxZoom),
            AssetTypeZoomRangeInput.SummaryArguments(type.MinZoom, type.MaxZoom));

    private string? ZoomRangeError => _newTypeZoomProblem?.Error is { } error
        ? L.GetString(AssetTypeZoomRangeInput.ErrorKey(error), AssetTypeZoomRange.LowestZoom, AssetTypeZoomRange.HighestZoom)
        : null;

    private string? RoleError => _newTypeRoleProblem is { Error: { } error } problem
        ? L.GetString(AssetTypeRolesInput.ErrorKey(error), AssetTypeRolesInput.ErrorArguments(error, problem.OffendingRole))
        : null;

    // Rendered only when true, so a valid field carries no aria-invalid attribute at all.
    private static string? AriaInvalid(bool invalid) => invalid ? "true" : null;

    private void ToggleExpand(Guid typeId) =>
        _expandedTypeId = _expandedTypeId == typeId ? null : typeId;

    private string GeometryTypeLabel(GeometryType type) => type switch
    {
        GeometryType.Point => L["map.draw.point"],
        GeometryType.LineString => L["map.draw.line"],
        GeometryType.Polygon => L["map.draw.polygon"],
        _ => type.ToString()
    };

    /// <summary>Layers matching <paramref name="geometryType"/>, or all layers when unset (any geometry).</summary>
    private IReadOnlyList<Layer> LayersForGeometry(GeometryType? geometryType) =>
        geometryType is null
            ? [.. Repository.GetLayers()]
            : [.. Repository.GetLayers().Where(l => l.GeometryType == geometryType)];

    private void OnNewTypeAllowedGeometryChanged(string? value)
    {
        _newTypeAllowedGeometry = string.IsNullOrEmpty(value) ? null : Enum.Parse<GeometryType>(value);
        // The previously picked default layer may no longer match the new geometry filter.
        _newTypeDefaultLayerId = null;
    }

    private void OnNewTypeMarkerShapeChanged(MarkerShape? shape) => _newTypeMarkerShape = shape;

    private void OnNewTypeDefaultLayerChanged(string? value) =>
        _newTypeDefaultLayerId = string.IsNullOrEmpty(value) ? null : Guid.Parse(value);

    private void AddNewTypeRoles()
    {
        var result = AssetTypeRolesInput.Add(_newTypeRoles, _newTypeRoleText);
        _newTypeRoleProblem = result.IsValid ? null : result;
        if (!result.IsValid) return;

        _newTypeRoles = result.Roles;
        _newTypeRoleText = string.Empty;
    }

    private void RemoveNewTypeRole(string role)
    {
        _newTypeRoles = AssetTypeRolesInput.Remove(_newTypeRoles, role);
        _newTypeRoleProblem = null;
    }

    private void OnNewTypeRoleKeyDown(KeyboardEventArgs e)
    {
        if (string.Equals(e.Key, "Enter", StringComparison.Ordinal)) AddNewTypeRoles();
    }

    private async Task SaveNewType()
    {
        if (string.IsNullOrWhiteSpace(_newTypeName)) return;

        // Text still in the role field counts, so a typed-but-not-added role is never dropped.
        AddNewTypeRoles();
        if (_newTypeRoleProblem is not null) return;

        _newTypeSchemaError = null;
        var zoom = AssetTypeZoomRangeInput.Parse(_newTypeMinZoom, _newTypeMaxZoom);
        _newTypeZoomProblem = zoom.IsValid ? null : zoom;
        if (!zoom.IsValid) return;

        var schemaJson = _newTypeAttributesSchemaJson.Trim();
        if (schemaJson.Length > 0)
        {
            try { JsonDocument.Parse(schemaJson); }
            catch (JsonException)
            {
                _newTypeSchemaError = L["map.layers.invalidJson"];
                return;
            }
        }

        var newType = new AssetType
        {
            Name = _newTypeName.Trim(),
            Color = _newTypeColor,
            AllowedGeometryType = _newTypeAllowedGeometry,
            DefaultLayerId = _newTypeDefaultLayerId,
            MarkerShape = _newTypeAllowedGeometry is null or GeometryType.Point ? _newTypeMarkerShape : null,
            IconUrl = _newTypeMarkerShape == MarkerShape.Icon ? _newTypeIconUrl.Trim() : string.Empty,
            IconTint = _newTypeMarkerShape == MarkerShape.Icon && _newTypeIconTint ? true : null,
            AttributesSchemaJson = schemaJson.Length > 0 ? schemaJson : null,
            MinZoom = zoom.MinZoom,
            MaxZoom = zoom.MaxZoom,
            Roles = _newTypeRoles
        };
        Repository.AddAssetType(newType);
        ResetNewTypeForm();

        // Adding a type raises no repository event, so the map is told about its range here.
        await SyncZoomRangesAsync();
    }

    private Task SyncZoomRangesAsync() =>
        LayerDisplay.SyncZoomRangesAsync(MapContext.MapDivId, Repository.GetAssetTypes());

    private void ResetNewTypeForm()
    {
        _newTypeName = string.Empty;
        _newTypeColor = "#89b4fa";
        _newTypeAllowedGeometry = null;
        _newTypeDefaultLayerId = null;
        _newTypeMarkerShape = null;
        _newTypeIconUrl = string.Empty;
        _newTypeIconTint = false;
        _newTypeAttributesSchemaJson = string.Empty;
        _newTypeSchemaError = null;
        _newTypeMinZoom = string.Empty;
        _newTypeMaxZoom = string.Empty;
        _newTypeZoomProblem = null;
        _newTypeRoles = [];
        _newTypeRoleText = string.Empty;
        _newTypeRoleProblem = null;
        _addingNew = false;
    }

    private async Task DeleteType(AssetType type)
    {
        Repository.DeleteAssetType(type.Id);
        if (_expandedTypeId == type.Id) _expandedTypeId = null;

        // Its features fall back to "no type": switch them back on and drop the type's range.
        if (!IsVisible(type)) await ToggleLayer(type, visible: true);
        await SyncZoomRangesAsync();
    }
}
