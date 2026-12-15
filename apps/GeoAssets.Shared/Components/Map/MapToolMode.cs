namespace GeoAssets.Shared.Components.Map;

/// <summary>The mode of the map tool bar (XD01-687): exactly one is active, and the map starts in <see cref="Navigate"/>.</summary>
public enum MapToolMode
{
    /// <summary>Pan and zoom; a feature click opens the feature.</summary>
    Navigate,

    /// <summary>A selection tool is armed (click, box or fence).</summary>
    Select,

    /// <summary>A feature is being drawn.</summary>
    Draw
}
