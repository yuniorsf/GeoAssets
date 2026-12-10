using System.Text.RegularExpressions;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Provider.Rest;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>
/// XD01-626: MAUI's pole census looks its pole up through <see cref="IGeoCoreClient"/>, whose requests go through a
/// named client of their own, not "GeoAssetsServer". Without the signed-in user's token on that client the kernel answers
/// 401 and the pole never loads. MauiProgram can't be composed here (it needs a MAUI builder), so this pins both halves:
/// the name the client asks for, and MauiProgram giving that name MsalAuthorizationHandler.
/// </summary>
public sealed class MauiGeoCoreClientTokenTests
{
    [Fact]
    public void GeoCoreRestClient_AsksForTheNamedClientMauiAuthenticates()
    {
        var factory = new RecordingHttpClientFactory();
        var services = new ServiceCollection();
        services.AddGeoCoreRestClient("http://localhost:8090/api/geoassets");
        services.AddSingleton<IHttpClientFactory>(factory);

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<IGeoCoreClient>();

        factory.Names.Should().Equal(MauiAuthenticatedClientNames());
    }

    [Fact]
    public void MauiProgram_AttachesTheSignInHandlerToTheGeoCoreClient()
    {
        MauiAuthenticatedClientNames().Should().Contain("GeoAssetsServer:default");
    }

    private static List<string> MauiAuthenticatedClientNames()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "apps", "GeoAssets.MAUI", "MauiProgram.cs"));
        return Regex.Matches(
                source,
                """AddHttpClient\("(?<name>GeoAssetsServer:[^"]+)"\)\s*\.AddHttpMessageHandler<MsalAuthorizationHandler>\(\)""",
                RegexOptions.None,
                TimeSpan.FromSeconds(5))
            .Select(m => m.Groups["name"].Value)
            .ToList();
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GeoAssets.sln")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("GeoAssets.sln not found above the test output.");
    }

    private sealed class RecordingHttpClientFactory : IHttpClientFactory
    {
        public List<string> Names { get; } = [];

        public HttpClient CreateClient(string name)
        {
            Names.Add(name);
            return new HttpClient();
        }
    }
}
