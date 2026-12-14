using FluentAssertions;
using GeoAssets.Identity.Directory;
using GeoAssets.NeutralOperator.Application.Organizations;
using GeoAssets.NeutralOperator.Modules.Organizations;
using GeoAssets.NeutralOperator.Server.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.NeutralOperator.Server.Tests.Registration;

/// <summary>
/// <see cref="DirectoryOrganizationNameReader"/> (XD01-683), the module's <see cref="IOrganizationNameReader"/>: the host's
/// identity directory asked for organizations only, in one lookup for any number of ids (one per
/// <see cref="IdentityDisplayNameRequest.MaxIds"/> beyond that), none for an empty input; unknown ids and
/// <see cref="Guid.Empty"/> are absent from the answer.
/// </summary>
public sealed class DirectoryOrganizationNameReaderTests
{
    private static readonly Guid Known = new("a1a1a1a1-0000-4000-8000-000000000683");
    private static readonly Guid AlsoKnown = new("a2a2a2a2-0000-4000-8000-000000000683");

    [Fact]
    public void Constructor_NullDirectory_ThrowsArgumentNullException()
    {
        var act = () => new DirectoryOrganizationNameReader(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task GetNamesAsync_ManyIds_AsksTheDirectoryOnce_ForOrganizationsOnly()
    {
        var directory = new CountingDirectory(new Dictionary<Guid, string> { [Known] = "Provedor Um", [AlsoKnown] = "Provedor Dois" });
        var unknown = Guid.NewGuid();
        using var cts = new CancellationTokenSource();

        var names = await new DirectoryOrganizationNameReader(directory).GetNamesAsync([Known, AlsoKnown, unknown, Known, Guid.Empty], cts.Token);

        directory.Requests.Should().ContainSingle("every organization is resolved in one lookup");
        directory.Requests[0].UserIds.Should().BeEmpty();
        directory.Requests[0].OrganizationIds.Should().BeEquivalentTo([Known, AlsoKnown, unknown], "each id once, never the empty one");
        directory.Tokens.Should().Equal(cts.Token);
        names.Should().BeEquivalentTo(new Dictionary<Guid, string> { [Known] = "Provedor Um", [AlsoKnown] = "Provedor Dois" });
    }

    [Fact]
    public async Task GetNamesAsync_NoIds_AnswersAnEmptyMap_WithoutALookup()
    {
        var directory = new CountingDirectory(new Dictionary<Guid, string> { [Known] = "Provedor Um" });

        var names = await new DirectoryOrganizationNameReader(directory).GetNamesAsync([], CancellationToken.None);

        names.Should().BeEmpty();
        directory.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task GetNamesAsync_OnlyTheEmptyId_AnswersAnEmptyMap_WithoutALookup()
    {
        var directory = new CountingDirectory(new Dictionary<Guid, string>());

        var names = await new DirectoryOrganizationNameReader(directory).GetNamesAsync([Guid.Empty], CancellationToken.None);

        names.Should().BeEmpty();
        directory.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task GetNamesAsync_MoreIdsThanOneRequestHolds_AsksInChunksOfTheMaximum()
    {
        var ids = Enumerable.Range(0, IdentityDisplayNameRequest.MaxIds + 1).Select(_ => Guid.NewGuid()).ToList();
        var directory = new CountingDirectory(new Dictionary<Guid, string> { [ids[^1]] = "O último" });

        var names = await new DirectoryOrganizationNameReader(directory).GetNamesAsync(ids, CancellationToken.None);

        directory.Requests.Should().HaveCount(2);
        directory.Requests.Should().OnlyContain(r => r.OrganizationIds.Count <= IdentityDisplayNameRequest.MaxIds);
        names.Should().ContainSingle().Which.Value.Should().Be("O último");
    }

    [Fact]
    public async Task GetNamesAsync_ADirectoryThatResolvesNothing_AnswersAnEmptyMap()
    {
        var names = await new DirectoryOrganizationNameReader(new NoIdentityDisplayNameDirectory()).GetNamesAsync([Known], CancellationToken.None);

        names.Should().BeEmpty();
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("SubCategory", "ServiceOrder")]
    public async Task TheHost_ResolvesTheModulesDirectoryReader()
    {
        await using var host = await NeutralOperatorHost.StartAsync();
        await using var scope = host.Services.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<IOrganizationNameReader>().Should().BeOfType<DirectoryOrganizationNameReader>();
    }

    /// <summary>Knows <paramref name="organizations"/>; records every request and its token.</summary>
    private sealed class CountingDirectory(IReadOnlyDictionary<Guid, string> organizations) : IIdentityDisplayNameDirectory
    {
        public List<IdentityDisplayNameRequest> Requests { get; } = [];
        public List<CancellationToken> Tokens { get; } = [];

        public Task<IdentityDisplayNames> ResolveAsync(IdentityDisplayNameRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            Tokens.Add(ct);
            var known = request.OrganizationIds
                .Where(organizations.ContainsKey)
                .ToDictionary(id => id, id => organizations[id]);
            return Task.FromResult(new IdentityDisplayNames(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), known));
        }
    }
}
