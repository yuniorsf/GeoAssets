using System.Net;
using System.Text.Json;
using FluentAssertions;
using GeoAssets.Core.Interfaces;
using GeoAssets.Core.Models;
using GeoAssets.Core.Models.Geometry;
using GeoAssets.Core.Services;
using Xunit;

namespace GeoAssets.Provider.Rest.Tests;

/// <summary>
/// XD01-586 — confirmed writes (<see cref="IConfirmedFeatureWriter"/>) that fail on their way out, and the versions a
/// refused write rolls back to.
/// <list type="bullet">
///   <item>A write whose sending throws anything but the network's failure or the caller's own cancellation — no access
///   token could be acquired (the Web's <c>AccessTokenNotAvailableException</c>), a handler's failure — is
///   <see cref="FeatureWriteOutcome.NotSent"/>: rolled back to the confirmed version (a create withdrawn, a delete put
///   back) and reported once through <see cref="IConfirmedFeatureWriter.WriteRejected"/>, on the kernel's entry and a
///   silo's, through the async and the synchronous writes. The caller's own cancellation stays rolled back and thrown,
///   not reported.</item>
///   <item>A feature <c>GetAll</c>, <c>Search</c> or a spatial read handed out, edited in place before any
///   <c>GetById</c> and refused, rolls back to the server's version — the catalog's slice of <c>GET features</c> —, and
///   one a bulk add or load handed in to the version that bulk write sent.</item>
/// </list>
/// </summary>
public sealed class RestAssetProviderUnsentWritesTests
{
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(10);

    /// <summary>What an authorization handler throws when it can't acquire a token: not an HTTP failure.</summary>
    private static readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> NoToken =
        (_, _) => Task.FromException<HttpResponseMessage>(new InvalidOperationException("No access token could be acquired."));

    private static readonly FeatureWriteResult NotSent = new(FeatureWriteOutcome.NotSent);

    private static GeoFeature Pole(string id, string name, string? scopeId = null)
    {
        var feature = new GeoFeature { Id = id, Geometry = new GeoPoint(-38.5, -12.9), Properties = { Name = name } };
        if (scopeId is not null) feature.Properties.CustomAttributes["scopeId"] = scopeId;
        return feature;
    }

    private static RoutedRestServer FailingEveryWrite(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fail) =>
        new RoutedRestServer().WithFullWriteAccess()
            .OnJson("GET features", new[] { Pole("p1", "Catalog", "s1") })
            .OnJson("GET features/p1", Pole("p1", "Catalog", "s1"))
            .On("POST features", fail)
            .On("PUT features/p1", fail)
            .On("DELETE features/p1", fail);

    /// <summary>Connects; a silo's entry reads <c>p1</c> by id first, as the map does before editing a silo's feature.</summary>
    private static async Task<RestAssetProvider> ConnectAsync(RoutedRestServer server, string? tenantDomain)
    {
        var provider = await server.ConnectAsync(tenantDomain);
        if (tenantDomain is not null) await provider.GetByIdAsync("p1");
        return provider;
    }

    private static List<FeatureWriteRejectedEventArgs> RecordRejections(IConfirmedFeatureWriter writer)
    {
        var rejections = new List<FeatureWriteRejectedEventArgs>();
        writer.WriteRejected += (_, e) => rejections.Add(e);
        return rejections;
    }

    // ── A write that fails on its way out ────────────────────────────────────

    public static TheoryData<FeatureWriteKind, string?> KindsOnBothEntries => new()
    {
        { FeatureWriteKind.Add, null },
        { FeatureWriteKind.Update, null },
        { FeatureWriteKind.Delete, null },
        { FeatureWriteKind.Add, RoutedRestServer.Silo },
        { FeatureWriteKind.Update, RoutedRestServer.Silo },
        { FeatureWriteKind.Delete, RoutedRestServer.Silo },
    };

    [Theory]
    [MemberData(nameof(KindsOnBothEntries))]
    public async Task ATokenFailure_IsNotSent_RolledBack_AndReportedOnce(FeatureWriteKind kind, string? tenantDomain)
    {
        var provider = await ConnectAsync(FailingEveryWrite(NoToken), tenantDomain);
        var rejections = RecordRejections(provider);
        var log = new FeatureEventLog(provider);
        var held = provider.AsSync().GetById("p1")!;

        var result = kind switch
        {
            FeatureWriteKind.Add => await provider.AddAsync(Pole("n1", "New pole", "s1")),
            FeatureWriteKind.Update => await provider.UpdateAsync(Edit(held)),
            _ => await provider.DeleteAsync("p1"),
        };

        result.Should().Be(NotSent);
        rejections.Should().ContainSingle().Which.Should().Match<FeatureWriteRejectedEventArgs>(e =>
            e.Kind == kind && e.Result == NotSent && e.FeatureId == (kind == FeatureWriteKind.Add ? "n1" : "p1"));
        provider.AsSync().GetById("n1").Should().BeNull("a create that was not sent is withdrawn");
        var restored = provider.AsSync().GetById("p1");
        restored.Should().NotBeNull("a delete that was not sent is put back");
        restored!.Properties.Name.Should().Be("Catalog");
        restored.Properties.CustomAttributes.Should().NotContainKey("status");
        log.Events.Should().Equal(kind switch
        {
            FeatureWriteKind.Add => ["added:n1", "changed", "deleted:n1", "changed"],
            FeatureWriteKind.Update => ["updated:p1", "changed", "updated:p1", "changed"],
            _ => new[] { "deleted:p1", "changed", "updated:p1", "changed" },
        });
    }

    [Theory]
    [MemberData(nameof(KindsOnBothEntries))]
    public async Task ATokenFailure_OfASynchronousWrite_IsRolledBack_AndReportedOnce(FeatureWriteKind kind, string? tenantDomain)
    {
        var provider = await ConnectAsync(FailingEveryWrite(NoToken), tenantDomain);
        var rejected = new TaskCompletionSource<FeatureWriteRejectedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rejections = 0;
        provider.WriteRejected += (_, e) =>
        {
            Interlocked.Increment(ref rejections);
            rejected.TrySetResult(e);
        };
        var held = provider.AsSync().GetById("p1")!;

        switch (kind)
        {
            case FeatureWriteKind.Add: provider.AsSync().Add(Pole("n1", "New pole", "s1")); break;
            case FeatureWriteKind.Update: provider.AsSync().Update(Edit(held)); break;
            default: provider.AsSync().Delete("p1"); break;
        }
        var e = await rejected.Task.WaitAsync(EventTimeout);
        await Task.Delay(100);

        e.Kind.Should().Be(kind);
        e.Result.Should().Be(NotSent);
        rejections.Should().Be(1);
        provider.AsSync().GetById("n1").Should().BeNull();
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Catalog");
    }

    [Fact]
    public async Task AnyOtherException_OnTheWayOut_IsNotSent_TooButTheNetworksFailureStaysFailed()
    {
        var thrown = new Queue<Exception>([new OperationCanceledException("A handler gave up."), new HttpRequestException("refused")]);
        var provider = await ConnectAsync(
            FailingEveryWrite((_, _) => Task.FromException<HttpResponseMessage>(thrown.Dequeue())), tenantDomain: null);

        var first = await provider.UpdateAsync(Pole("p1", "Edited"));
        var second = await provider.UpdateAsync(Pole("p1", "Edited again"));

        first.Should().Be(NotSent, "a cancellation that is not the caller's is not the caller's decision");
        second.Should().Be(new FeatureWriteResult(FeatureWriteOutcome.Failed, null, "The server could not be reached."));
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Catalog");
    }

    [Fact]
    public async Task TheCallersCancellation_OfAWriteFailingOnItsWayOut_IsRolledBack_AndThrown_NotReported()
    {
        using var cts = new CancellationTokenSource();
        var provider = await ConnectAsync(FailingEveryWrite(async (_, ct) =>
        {
            await cts.CancelAsync();
            throw new OperationCanceledException(ct);
        }), tenantDomain: null);
        var rejections = RecordRejections(provider);

        var write = () => provider.UpdateAsync(Pole("p1", "Edited"), cts.Token);

        await write.Should().ThrowAsync<OperationCanceledException>();
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Catalog");
        rejections.Should().BeEmpty();
    }

    [Fact]
    public async Task ASilosDelete_OfAFeatureOnlyOnItsTiles_WhoseReadFailsOnItsWayOut_IsNotSent_AndReportedOnce()
    {
        var server = new RoutedRestServer().WithFullWriteAccess()
            .On("GET features/t1", NoToken)
            .On("DELETE features/t1", HttpStatusCode.NoContent);
        var provider = await server.ConnectAsync();
        var rejections = RecordRejections(provider);
        var log = new FeatureEventLog(provider);

        var result = await provider.DeleteAsync("t1");

        result.Should().Be(NotSent);
        rejections.Should().ContainSingle().Which.Kind.Should().Be(FeatureWriteKind.Delete);
        server.Keys.Should().NotContain("DELETE features/t1", "nothing it could not put back is deleted");
        log.Events.Should().BeEmpty("nothing was applied");
    }

    // ── The version a refused write of an instance edited in place rolls back to ──

    public static TheoryData<string> Reads => new() { "GetAll", "Search", "GetByAssetType", "GetIntersecting", "GetNearby" };

    [Theory]
    [MemberData(nameof(Reads))]
    public async Task AFeatureAReadHandedOut_EditedInPlaceBeforeAnyGetById_AndRefused_RollsBackToTheServersVersion(string read)
    {
        var server = new RoutedRestServer()
            .OnJson("GET features", new[] { Pole("p1", "Catalog") })
            .On("PUT features/p1", HttpStatusCode.Forbidden, """{"reason":"Not in your organization."}""");
        var provider = await server.ConnectAsync(tenantDomain: null);
        var rejected = RejectionOf(provider);
        var held = HandOut(provider, read);
        held.Properties.Name = "Edited";
        held.Properties.CustomAttributes["status"] = "edited";
        held.Geometry = new GeoPoint(-38.6, -13.0);

        provider.AsSync().Update(held);
        var e = await rejected.WaitAsync(EventTimeout);

        e.Result.Outcome.Should().Be(FeatureWriteOutcome.Forbidden);
        var restored = provider.AsSync().GetById("p1")!;
        restored.Properties.Name.Should().Be("Catalog");
        restored.Properties.CustomAttributes.Should().NotContainKey("status");
        ((GeoPoint)restored.Geometry!).Coordinates.Should().Equal(-38.5, -12.9);
        server.Keys.Should().NotContain("GET features/p1", "the catalog's own version is kept, nothing is read again");
    }

    [Fact]
    public async Task AFeatureTheCatalogHandedOut_AndTokenlessly_EditedInPlace_RollsBackToTheServersVersion()
    {
        var provider = await ConnectAsync(FailingEveryWrite(NoToken), tenantDomain: null);
        var rejected = RejectionOf(provider);
        var held = provider.GetAll().Single();
        held.Properties.Name = "Edited";

        provider.AsSync().Update(held);
        (await rejected.WaitAsync(EventTimeout)).Result.Should().Be(NotSent);

        provider.GetAll().Single().Properties.Name.Should().Be("Catalog");
    }

    [Theory]
    [InlineData("AddRange")]
    [InlineData("LoadAll")]
    public async Task AFeatureABulkWriteHandedIn_EditedInPlace_AndRefused_RollsBackToTheVersionTheBulkWriteSent(string bulk)
    {
        var server = new RoutedRestServer().On("PUT features/b1", HttpStatusCode.Forbidden);
        var provider = await server.ConnectAsync(tenantDomain: null);
        var pole = Pole("b1", "Imported");
        var addRange = string.Equals(bulk, "AddRange", StringComparison.Ordinal);
        if (addRange) provider.AddRange([pole]);
        else provider.LoadAll([pole]);
        var key = addRange ? "POST features/bulk" : "POST features/load";
        await WaitUntilAsync(() => server.Keys.Contains(key, StringComparer.Ordinal));
        var held = provider.GetAll().Single();
        held.Properties.Name = "Edited";

        var result = await provider.UpdateAsync(held);

        result.Outcome.Should().Be(FeatureWriteOutcome.Forbidden);
        provider.AsSync().GetById("b1")!.Properties.Name.Should().Be("Imported");
        var sent = JsonSerializer.Deserialize<GeoFeature[]>(
            server.Sent.Single(r => string.Equals(r.Key, key, StringComparison.Ordinal)).Body!, GeoJsonSerializer.Options)!;
        sent.Should().ContainSingle().Which.Properties.Name.Should().Be("Imported", "the bulk body is the version kept");
    }

    [Fact]
    public async Task EachFeatureOfTheCatalog_RollsBackToExactlyItsOwnSlice_WhateverItsStringsAndGeometryHold()
    {
        GeoFeature[] catalog =
        [
            Pole("p1", "Brackets ] } [ { and, commas"),
            new GeoFeature
            {
                Id = "a2",
                Geometry = new GeoPolygon([(-38.5, -12.9), (-38.4, -12.9), (-38.4, -12.8), (-38.5, -12.9)]),
                Properties = { Name = "Quotes \" and \\ backslashes \\\" ,]", CustomAttributes = { ["nested"] = "[{\"x\":[1,2]}]" } },
            },
            Pole("p3", "Ünïcødé — 東京, \u0022escaped\u0022"),
        ];
        var server = new RoutedRestServer().OnJson("GET features", catalog);
        foreach (var feature in catalog) server.On($"PUT features/{feature.Id}", HttpStatusCode.Forbidden);
        var provider = await server.ConnectAsync(tenantDomain: null);
        var expected = catalog.ToDictionary(f => f.Id, f => JsonSerializer.Serialize(f, GeoJsonSerializer.Options), StringComparer.Ordinal);

        foreach (var held in provider.GetAll())
        {
            held.Properties.Name = "Edited";
            held.Geometry = new GeoPoint(0, 0);
            (await provider.UpdateAsync(held)).Outcome.Should().Be(FeatureWriteOutcome.Forbidden);
        }

        provider.GetAll().Should().HaveCount(3).And.AllSatisfy(restored =>
        {
            // The rollback stamps UpdatedAt (the cache's Update); everything else is the server's.
            restored.Properties.UpdatedAt = catalog.Single(f => string.Equals(f.Id, restored.Id, StringComparison.Ordinal)).Properties.UpdatedAt;
            JsonSerializer.Serialize(restored, GeoJsonSerializer.Options).Should().Be(expected[restored.Id]);
        });
    }

    [Fact]
    public async Task ACatalogWrittenByAnotherSerializer_RawEscapesAndWhitespace_RollsBackEachFeatureToItsOwnSlice()
    {
        const string body = """
            [ { "id" : "r1", "properties" : { "name" : "quote \" then ,]} \\" } } ,
              null ,
              { "id" : "r2", "properties" : { "name" : "tail \\\" ,[{" } } ]
            """;
        var server = new RoutedRestServer().On("GET features", HttpStatusCode.OK, body)
            .On("PUT features/r1", HttpStatusCode.Forbidden).On("PUT features/r2", HttpStatusCode.Forbidden);
        var provider = await server.ConnectAsync(tenantDomain: null);

        foreach (var held in provider.GetAll())
        {
            held.Properties.Name = "Edited";
            (await provider.UpdateAsync(held)).Outcome.Should().Be(FeatureWriteOutcome.Forbidden);
        }

        provider.AsSync().GetById("r1")!.Properties.Name.Should().Be("quote \" then ,]} \\");
        provider.AsSync().GetById("r2")!.Properties.Name.Should().Be("tail \\\" ,[{");
    }

    [Fact]
    public async Task ACatalogOfNull_IsEmpty_AndItsNullElementsAreSkipped()
    {
        var empty = await new RoutedRestServer().On("GET features", HttpStatusCode.OK, "null").ConnectAsync(tenantDomain: null);
        var skipped = await new RoutedRestServer()
            .On("GET features", HttpStatusCode.OK, $"[null,{JsonSerializer.Serialize(Pole("p1", "Catalog"), GeoJsonSerializer.Options)}]")
            .ConnectAsync(tenantDomain: null);

        empty.GetAll().Should().BeEmpty();
        skipped.GetAll().Should().ContainSingle().Which.Id.Should().Be("p1");
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("[{\"id\":")]
    public async Task ACatalogThatIsNotAJsonArray_FailsTheConnect(string body)
    {
        var connect = () => new RoutedRestServer().On("GET features", HttpStatusCode.OK, body).ConnectAsync(tenantDomain: null);

        (await connect.Should().ThrowAsync<InvalidOperationException>()).WithInnerException<JsonException>();
    }

    private static GeoFeature Edit(GeoFeature feature)
    {
        feature.Properties.Name = "Edited";
        feature.Properties.CustomAttributes["status"] = "edited";
        return feature;
    }

    private static GeoFeature HandOut(RestAssetProvider provider, string read) => read switch
    {
        "GetAll" => provider.GetAll().Single(),
        "Search" => provider.Search("Catalog").Single(),
        "GetByAssetType" => provider.GetByAssetType(provider.GetAll().Single().Properties.AssetTypeId).Single(),
        "GetIntersecting" => provider.GetIntersecting(new GeoPoint(-38.5, -12.9).Buffer(0.01)).Single(),
        "GetNearby" => provider.GetNearby(new GeoPoint(-38.5, -12.9), 0.01).Single(),
        _ => throw new ArgumentOutOfRangeException(nameof(read)),
    };

    private static Task<FeatureWriteRejectedEventArgs> RejectionOf(IConfirmedFeatureWriter writer)
    {
        var rejected = new TaskCompletionSource<FeatureWriteRejectedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        writer.WriteRejected += (_, e) => rejected.TrySetResult(e);
        return rejected.Task;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (waited.Elapsed > EventTimeout) throw new TimeoutException("The condition did not hold in time.");
            await Task.Delay(25);
        }
    }
}
