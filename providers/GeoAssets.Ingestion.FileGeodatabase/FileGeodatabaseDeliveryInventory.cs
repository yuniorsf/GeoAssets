using GeoAssets.Ingestion.Model;
using GeoAssets.Ingestion.Profiles;
using GeoAssets.Ingestion.Sources;

namespace GeoAssets.Ingestion.FileGeodatabase;

/// <summary>
/// XD01-455: inventories a File Geodatabase delivery (ANEEL's BDGD): the root is the <c>.gdb</c> folder itself or a
/// folder holding exactly one; it has one region, <c>""</c>. Each profile layer is the container layer named by its
/// <see cref="LayerDefinition.FileStem"/> (ignoring case); a missing layer or join table is a
/// <see cref="ImportIssueCodes.MissingLayer"/> warning. The working CRS is SIRGAS 2000 / UTM in the zone of the layers'
/// union extent (<see cref="LayerFileSet.CrsWkt"/>; the layer's own is <see cref="LayerFileSet.SourceCrsWkt"/>). A layer
/// whose extent is out of lon/lat range or outside the profile's <see cref="ISourceProfile.AreaLayer"/> extent plus 0.1°
/// (Brazil's without one), or whose first 10 000 shapes collapse onto too few UTM X positions, is
/// <see cref="ImportIssueCodes.CorruptGeometry"/> and <see cref="LayerVerdict.Unusable"/>. The three paths of every file
/// set name the container, which holds geometry, attributes and index alike.
/// </summary>
public sealed class FileGeodatabaseDeliveryInventory : ISourceInventory
{
    private const string ContainerExtension = ".gdb";

    public async Task<DeliveryInventory> InspectAsync(string rootPath, ISourceProfile profile, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(profile);
        var container = ResolveContainer(rootPath);
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        using var gdb = GdbDataSource.OpenReadOnly(container);
        return new ContainerInspection(gdb, profile, cancellationToken).Inspect();
    }

    /// <exception cref="DirectoryNotFoundException">The root does not exist.</exception>
    /// <exception cref="InvalidDataException">The root is neither a <c>.gdb</c> nor a folder holding exactly one.</exception>
    private static string ResolveContainer(string rootPath)
    {
        var root = Path.GetFullPath(rootPath);
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"The delivery folder '{rootPath}' does not exist.");
        if (IsContainer(root))
            return root;

        var containers = Directory.EnumerateDirectories(root).Where(IsContainer).Order(StringComparer.Ordinal).ToList();
        return containers.Count switch
        {
            1 => containers[0],
            0 => throw new InvalidDataException($"The delivery folder '{rootPath}' holds no File Geodatabase (.gdb)."),
            _ => throw new InvalidDataException(
                $"The delivery folder '{rootPath}' holds {containers.Count} File Geodatabases ({string.Join(", ", containers.Select(Path.GetFileName))}); point --root at one of them."),
        };
    }

    private static bool IsContainer(string directory) =>
        string.Equals(Path.GetExtension(Path.TrimEndingDirectorySeparator(directory)), ContainerExtension, StringComparison.OrdinalIgnoreCase);
}
