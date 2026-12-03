namespace GeoAssets.Provider.Integration.Tests;

/// <summary>The checkout this suite runs from: the nearest ancestor of the test assembly holding <c>GeoAssets.sln</c>.</summary>
internal static class RepositoryRoot
{
    public static string Path { get; } = Find();

    private static string Find()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(directory.FullName, "GeoAssets.sln")))
                return directory.FullName;
        }

        throw new InvalidOperationException($"No GeoAssets.sln above {AppContext.BaseDirectory}.");
    }
}
