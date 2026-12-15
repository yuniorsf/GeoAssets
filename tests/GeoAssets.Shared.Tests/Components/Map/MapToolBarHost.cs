using GeoAssets.Core.Models.Geometry;
using GeoAssets.Shared.Components.Map;
using GeoAssets.Shared.Interfaces;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace GeoAssets.Shared.Tests.Components.Map;

/// <summary>
/// XD01-687: hosts a <see cref="MapToolBar"/> the way <c>MapWorkspace</c> does — it owns the selection tool, count, busy
/// state and notice the bar gets, arms the requested selection tool (as the selection coordinator would), disarms the
/// selection tool when a drawing starts, empties the selection on Clear and drops the notice when dismissed — and records
/// every callback the bar raises, in order (<see cref="Events"/>: <c>tool:Box</c>, <c>draw:Point</c>, <c>draw:null</c>,
/// <c>clear</c>, <c>dismiss</c>, <c>order</c>).
/// </summary>
internal sealed class MapToolBarHost : ComponentBase
{
    [Parameter] public MapDrawDisabledReason? DrawDisabledReason { get; set; }

    [Parameter] public string? PreferencesKey { get; set; } = "geoassets.mapTools.user-1.kernel";

    /// <summary>Whether the host handles Create order (the chip offers it only then).</summary>
    [Parameter] public bool HandlesCreateOrder { get; set; } = true;

    [Parameter] public int InitialCount { get; set; }

    [Parameter] public bool InitialBusy { get; set; }

    [Parameter] public MapSelectionNotice? InitialNotice { get; set; }

    private bool _initialized;

    public MapSelectionTool SelectionTool { get; private set; }

    public int Count { get; private set; }

    public bool Busy { get; private set; }

    public MapSelectionNotice? Notice { get; private set; }

    public List<string> Events { get; } = [];

    public IEnumerable<MapSelectionTool> RequestedTools =>
        Events.Where(e => e.StartsWith("tool:", StringComparison.Ordinal)).Select(e => Enum.Parse<MapSelectionTool>(e["tool:".Length..]));

    public IEnumerable<string> DrawEvents => Events.Where(e => e.StartsWith("draw:", StringComparison.Ordinal));

    protected override void OnParametersSet()
    {
        if (_initialized) return;
        _initialized = true;
        Count = InitialCount;
        Busy = InitialBusy;
        Notice = InitialNotice;
    }

    /// <summary>Changes what the host's selection holds (as a resolved gesture or a cleared set would).</summary>
    public void SetSelection(int count, bool busy = false, MapSelectionNotice? notice = null)
    {
        Count = count;
        Busy = busy;
        Notice = notice;
        StateHasChanged();
    }

    /// <summary>Changes the selection tool behind the bar's back (as the coordinator's own reset would).</summary>
    public void SetSelectionTool(MapSelectionTool tool)
    {
        SelectionTool = tool;
        StateHasChanged();
    }

    private void OnSelectionToolRequested(MapSelectionTool tool)
    {
        Events.Add("tool:" + tool);
        SelectionTool = tool;
    }

    private void OnDrawModeChanged(GeometryType? geometry)
    {
        Events.Add("draw:" + (geometry?.ToString() ?? "null"));
        if (geometry is not null) SelectionTool = MapSelectionTool.None;
    }

    private void OnClearSelection()
    {
        Events.Add("clear");
        Count = 0;
    }

    private void OnNoticeDismissed()
    {
        Events.Add("dismiss");
        Notice = null;
    }

    private void OnCreateOrder() => Events.Add("order");

    protected override void BuildRenderTree(RenderTreeBuilder builder)
    {
        builder.OpenComponent<MapToolBar>(0);
        builder.AddComponentParameter(1, nameof(MapToolBar.SelectionTool), SelectionTool);
        builder.AddComponentParameter(2, nameof(MapToolBar.SelectionCount), Count);
        builder.AddComponentParameter(3, nameof(MapToolBar.SelectionBusy), Busy);
        builder.AddComponentParameter(4, nameof(MapToolBar.SelectionNotice), Notice);
        builder.AddComponentParameter(5, nameof(MapToolBar.DrawDisabledReason), DrawDisabledReason);
        builder.AddComponentParameter(6, nameof(MapToolBar.PreferencesKey), PreferencesKey);
        builder.AddComponentParameter(7, nameof(MapToolBar.OnSelectionToolRequested), EventCallback.Factory.Create<MapSelectionTool>(this, OnSelectionToolRequested));
        builder.AddComponentParameter(8, nameof(MapToolBar.OnDrawModeChanged), EventCallback.Factory.Create<GeometryType?>(this, OnDrawModeChanged));
        builder.AddComponentParameter(9, nameof(MapToolBar.OnClearSelection), EventCallback.Factory.Create(this, OnClearSelection));
        builder.AddComponentParameter(10, nameof(MapToolBar.OnNoticeDismissed), EventCallback.Factory.Create(this, OnNoticeDismissed));
        if (HandlesCreateOrder)
            builder.AddComponentParameter(11, nameof(MapToolBar.OnCreateOrder), EventCallback.Factory.Create(this, OnCreateOrder));
        builder.CloseComponent();
    }
}
