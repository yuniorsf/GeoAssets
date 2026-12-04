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
/// XD01-494 — <see cref="IConfirmedFeatureWriter"/> on a silo's and on the kernel's entry. A write is applied locally at
/// once (the feature events raised), sent (<c>POST features</c>, <c>PUT|DELETE features/{id}</c>), and answered: 2xx
/// <see cref="FeatureWriteOutcome.Succeeded"/>; 403 Forbidden, 404 NotFound, another 4xx Rejected, 5xx or an unreachable
/// server Failed — with the status and the body's <c>reason</c>, else <c>detail</c>, else <c>title</c>. A failure rolls the
/// local copy back to the last version the server confirmed (read by id or written), else the local one at the time of the
/// write; a create is withdrawn; then <see cref="IConfirmedFeatureWriter.WriteRejected"/> is raised once. A silo sends only
/// what its <c>write-access</c> covers (else <see cref="FeatureWriteOutcome.NotAllowed"/>, nothing sent), and its
/// synchronous Add/Update/Delete run the same confirmed write in the background; its bulk writes stay dropped. XD01-548 —
/// the kernel's synchronous Add/Update/Delete are confirmed the same way (an instance <c>GetById</c> handed out and edited
/// in place rolls back to the catalog's version), its bulk and catalog writes stay fire-and-forget.
/// </summary>
public sealed class RestAssetProviderConfirmedWritesTests
{
    private const string Unreachable = "The server could not be reached.";
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(10);

    private static GeoFeature Pole(string id, string name, string? scopeId = "s1")
    {
        var feature = new GeoFeature { Id = id, Geometry = new GeoPoint(-38.5, -12.9), Properties = { Name = name } };
        if (scopeId is not null) feature.Properties.CustomAttributes["scopeId"] = scopeId;
        return feature;
    }

    private static GeoFeature? Parse(string? body) =>
        body is null ? null : JsonSerializer.Deserialize<GeoFeature>(body, GeoJsonSerializer.Options);

    private static List<FeatureWriteRejectedEventArgs> RecordRejections(IConfirmedFeatureWriter writer)
    {
        var rejections = new List<FeatureWriteRejectedEventArgs>();
        writer.WriteRejected += (_, e) => rejections.Add(e);
        return rejections;
    }

    private static FeatureWriteAccess Scoped(params string[] scopeIds) => new(true, scopeIds);

    private static readonly FeatureWriteAccess All = new(true, null);

    // ── Success ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task AddAsync_PostsTheFeature_WithTheSilosHeader_AndKeepsIt()
    {
        var server = new RoutedRestServer().WithFullWriteAccess().On("POST features", HttpStatusCode.Created);
        var provider = await server.ConnectAsync();
        var log = new FeatureEventLog(provider);
        var rejections = RecordRejections(provider);
        var pole = Pole("p1", "New pole");

        var result = await provider.AddAsync(pole);

        result.Should().Be(FeatureWriteResult.Success);
        var post = server.Sent.Should().ContainSingle(r => r.Key == "POST features").Subject;
        post.TenantDomain.Should().Be(RoutedRestServer.Silo);
        Parse(post.Body)!.Id.Should().Be("p1");
        Parse(post.Body)!.Properties.Name.Should().Be("New pole");
        provider.AsSync().GetById("p1").Should().BeSameAs(pole);
        log.Events.Should().Equal("added:p1", "changed");
        rejections.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateAsync_PutsTheFeatureAtItsEscapedId()
    {
        var server = new RoutedRestServer().WithFullWriteAccess().On("PUT features/a%2Fb", HttpStatusCode.NoContent);
        var provider = await server.ConnectAsync();
        var log = new FeatureEventLog(provider);
        var pole = Pole("a/b", "Edited");

        var result = await provider.UpdateAsync(pole);

        result.Succeeded.Should().BeTrue();
        var put = server.Sent.Should().ContainSingle(r => r.Key == "PUT features/a%2Fb").Subject;
        Parse(put.Body)!.Properties.Name.Should().Be("Edited");
        put.TenantDomain.Should().Be(RoutedRestServer.Silo);
        provider.AsSync().GetById("a/b")!.Properties.Name.Should().Be("Edited");
        log.Events.Should().Equal("updated:a/b", "changed");
    }

    [Fact]
    public async Task DeleteAsync_DeletesTheFeature_AndForgetsTheCopyReadById()
    {
        var server = new RoutedRestServer().WithFullWriteAccess()
            .OnJson("GET features/p1", Pole("p1", "Pole 1"))
            .On("DELETE features/p1", HttpStatusCode.NoContent);
        var provider = await server.ConnectAsync();
        await provider.GetByIdAsync("p1");
        var log = new FeatureEventLog(provider);

        var result = await provider.DeleteAsync("p1");

        result.Succeeded.Should().BeTrue();
        server.Sent.Should().ContainSingle(r => r.Key == "DELETE features/p1").Which.Body.Should().BeNullOrEmpty();
        provider.AsSync().GetById("p1").Should().BeNull();
        log.Events.Should().Equal("deleted:p1", "changed");
    }

    [Fact]
    public async Task DeleteAsync_OfAFeatureOnlyOnTheSilosTiles_StillRaisesFeatureDeleted()
    {
        var server = new RoutedRestServer().WithFullWriteAccess().On("DELETE features/t1", HttpStatusCode.NoContent);
        var provider = await server.ConnectAsync();
        var log = new FeatureEventLog(provider);

        var result = await provider.DeleteAsync("t1");

        result.Succeeded.Should().BeTrue();
        log.Events.Should().Equal("deleted:t1", "changed");
    }

    [Fact]
    public async Task TheKernelsEntry_ConfirmsEachWrite_WithoutTheHeader_AndWithoutAskingForWriteAccess()
    {
        var server = new RoutedRestServer()
            .OnJson("GET features", new[] { Pole("p1", "Catalog") })
            .On("POST features", HttpStatusCode.Created)
            .On("PUT features/p1", HttpStatusCode.OK)
            .On("DELETE features/p2", HttpStatusCode.NoContent);
        var provider = await server.ConnectAsync(tenantDomain: null);
        var log = new FeatureEventLog(provider);

        var added = await provider.AddAsync(Pole("p2", "Added", scopeId: null));
        var updated = await provider.UpdateAsync(Pole("p1", "Edited", scopeId: null));
        var deleted = await provider.DeleteAsync("p2");

        new[] { added, updated, deleted }.Should().AllSatisfy(r => r.Should().Be(FeatureWriteResult.Success));
        server.Keys.Should().NotContain("GET features/write-access");
        server.Sent.Where(r => !r.Key.StartsWith("GET ", StringComparison.Ordinal))
            .Select(r => r.Key).Should().Equal("POST features", "PUT features/p1", "DELETE features/p2");
        server.Sent.Should().OnlyContain(r => r.TenantDomain == null);
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Edited");
        provider.AsSync().GetById("p2").Should().BeNull();
        log.Events.Should().Equal("added:p2", "changed", "updated:p1", "changed", "deleted:p2", "changed");
    }

    // ── Failure answers ───────────────────────────────────────────────────────

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, """{"reason":"Outside your scopes."}""", FeatureWriteOutcome.Forbidden, "Outside your scopes.")]
    [InlineData(HttpStatusCode.NotFound, """{"title":"Not Found","detail":"No feature p1."}""", FeatureWriteOutcome.NotFound, "No feature p1.")]
    [InlineData(HttpStatusCode.BadRequest, """{"title":"Invalid geometry"}""", FeatureWriteOutcome.Rejected, "Invalid geometry")]
    [InlineData(HttpStatusCode.Conflict, "", FeatureWriteOutcome.Rejected, null)]
    [InlineData(HttpStatusCode.UnprocessableEntity, """{"reason":"","detail":"Too large."}""", FeatureWriteOutcome.Rejected, "Too large.")]
    [InlineData(HttpStatusCode.Forbidden, """{"reason":42,"title":"Forbidden"}""", FeatureWriteOutcome.Forbidden, "Forbidden")]
    [InlineData(HttpStatusCode.InternalServerError, "oops, not json", FeatureWriteOutcome.Failed, null)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "[1,2]", FeatureWriteOutcome.Failed, null)]
    [InlineData(HttpStatusCode.BadGateway, """{"detail":"Upstream down."}""", FeatureWriteOutcome.Failed, "Upstream down.")]
    public async Task AFailedUpdate_AnswersTheOutcome_TheStatus_AndTheReason(
        HttpStatusCode status, string body, FeatureWriteOutcome outcome, string? reason)
    {
        var server = new RoutedRestServer().WithFullWriteAccess().On("PUT features/p1", status, body);
        var provider = await server.ConnectAsync();

        var result = await provider.UpdateAsync(Pole("p1", "Edited"));

        result.Should().Be(new FeatureWriteResult(outcome, (int)status, reason));
        result.Succeeded.Should().BeFalse();
    }

    [Theory]
    [InlineData(FeatureWriteKind.Add)]
    [InlineData(FeatureWriteKind.Update)]
    [InlineData(FeatureWriteKind.Delete)]
    public async Task EveryKind_MapsARefusal_OnTheKernelsEntryToo(FeatureWriteKind kind)
    {
        var server = new RoutedRestServer()
            .On("POST features", HttpStatusCode.Forbidden, """{"reason":"No."}""")
            .On("PUT features/p1", HttpStatusCode.Forbidden, """{"reason":"No."}""")
            .On("DELETE features/p1", HttpStatusCode.Forbidden, """{"reason":"No."}""");
        var provider = await server.ConnectAsync(tenantDomain: null);
        var rejections = RecordRejections(provider);

        var result = await WriteAsync(provider, kind, Pole("p1", "Edited"));

        result.Should().Be(new FeatureWriteResult(FeatureWriteOutcome.Forbidden, 403, "No."));
        rejections.Should().ContainSingle().Which.Kind.Should().Be(kind);
    }

    [Theory]
    [InlineData(FeatureWriteKind.Add)]
    [InlineData(FeatureWriteKind.Update)]
    [InlineData(FeatureWriteKind.Delete)]
    public async Task AnUnreachableServer_IsFailed_WithoutAStatus(FeatureWriteKind kind)
    {
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> refuse =
            (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("connection refused"));
        var server = new RoutedRestServer().WithFullWriteAccess()
            .On("POST features", refuse).On("PUT features/p1", refuse).On("DELETE features/p1", refuse);
        var provider = await server.ConnectAsync();

        var result = await WriteAsync(provider, kind, Pole("p1", "Edited"));

        result.Should().Be(new FeatureWriteResult(FeatureWriteOutcome.Failed, null, Unreachable));
    }

    [Fact]
    public async Task ATimeout_IsFailed_AsAnUnreachableServer()
    {
        var server = new RoutedRestServer().WithFullWriteAccess()
            .On("PUT features/p1", (_, _) => Task.FromException<HttpResponseMessage>(new TaskCanceledException("timed out")));
        var provider = await server.ConnectAsync();

        var result = await provider.UpdateAsync(Pole("p1", "Edited"));

        result.Should().Be(new FeatureWriteResult(FeatureWriteOutcome.Failed, null, Unreachable));
    }

    // ── Rollback ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARefusedUpdate_RestoresTheVersionTheServerConfirmed_EvenWhenTheSameInstanceWasEditedInPlace()
    {
        var server = new RoutedRestServer().WithFullWriteAccess()
            .OnJson("GET features/p1", Pole("p1", "v1"))
            .On("PUT features/p1", HttpStatusCode.Forbidden, """{"reason":"Outside your scopes."}""");
        var provider = await server.ConnectAsync();
        var fetched = await provider.GetByIdAsync("p1");
        var log = new FeatureEventLog(provider);
        fetched!.Properties.Name = "v2";
        fetched.Properties.CustomAttributes["status"] = "edited";

        var result = await provider.UpdateAsync(fetched);

        result.Outcome.Should().Be(FeatureWriteOutcome.Forbidden);
        Parse(server.Sent.Single(r => string.Equals(r.Key, "PUT features/p1", StringComparison.Ordinal)).Body)!.Properties.Name.Should().Be("v2");
        var restored = provider.AsSync().GetById("p1")!;
        restored.Properties.Name.Should().Be("v1");
        restored.Properties.CustomAttributes.Should().NotContainKey("status");
        restored.Properties.CustomAttributes.Should().Contain("scopeId", "s1");
        log.Events.Should().Equal("updated:p1", "changed", "updated:p1", "changed");
    }

    [Fact]
    public async Task ARefusedUpdate_AfterASuccessfulOne_RestoresTheVersionLastWritten()
    {
        var failNext = false;
        var server = new RoutedRestServer().WithFullWriteAccess()
            .On("PUT features/p1", () => RoutedRestServer.Respond(failNext ? HttpStatusCode.InternalServerError : HttpStatusCode.OK));
        var provider = await server.ConnectAsync();
        var pole = Pole("p1", "v2");
        (await provider.UpdateAsync(pole)).Succeeded.Should().BeTrue();

        failNext = true;
        pole.Properties.Name = "v3";
        var result = await provider.UpdateAsync(pole);

        result.Outcome.Should().Be(FeatureWriteOutcome.Failed);
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("v2");
    }

    [Fact]
    public async Task ARefusedUpdate_WithoutAConfirmedVersion_RestoresTheLocalOneAtTheTimeOfTheWrite()
    {
        var server = new RoutedRestServer()
            .OnJson("GET features", new[] { Pole("p1", "Catalog") })
            .On("PUT features/p1", HttpStatusCode.InternalServerError);
        var provider = await server.ConnectAsync(tenantDomain: null);

        var result = await provider.UpdateAsync(Pole("p1", "Edited"));

        result.Outcome.Should().Be(FeatureWriteOutcome.Failed);
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Catalog");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("coelba.local")]
    public async Task ARefusedAdd_WithdrawsTheFeature(string? tenantDomain)
    {
        var server = new RoutedRestServer().WithFullWriteAccess().On("POST features", HttpStatusCode.Forbidden);
        var provider = await server.ConnectAsync(tenantDomain);
        var log = new FeatureEventLog(provider);

        var result = await provider.AddAsync(Pole("p1", "New pole"));

        result.Outcome.Should().Be(FeatureWriteOutcome.Forbidden);
        provider.AsSync().GetById("p1").Should().BeNull();
        provider.GetAll().Should().BeEmpty();
        log.Events.Should().Equal("added:p1", "changed", "deleted:p1", "changed");
    }

    [Fact]
    public async Task ARefusedDelete_RestoresTheFeature()
    {
        var server = new RoutedRestServer().WithFullWriteAccess()
            .OnJson("GET features/p1", Pole("p1", "v1"))
            .On("DELETE features/p1", HttpStatusCode.InternalServerError);
        var provider = await server.ConnectAsync();
        await provider.GetByIdAsync("p1");
        var log = new FeatureEventLog(provider);

        var result = await provider.DeleteAsync("p1");

        result.Outcome.Should().Be(FeatureWriteOutcome.Failed);
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("v1");
        log.Events.Should().Equal("deleted:p1", "changed", "updated:p1", "changed");
    }

    [Fact]
    public async Task ARefusedDelete_OfAFeatureOnlyOnTheSilosTiles_ReadsItFirst_AndRestoresIt()
    {
        var server = new RoutedRestServer().WithFullWriteAccess()
            .OnJson("GET features/t1", Pole("t1", "On tiles"))
            .On("DELETE features/t1", HttpStatusCode.Forbidden);
        var provider = await server.ConnectAsync();
        var log = new FeatureEventLog(provider);

        var result = await provider.DeleteAsync("t1");

        result.Outcome.Should().Be(FeatureWriteOutcome.Forbidden);
        provider.AsSync().GetById("t1")!.Properties.Name.Should().Be("On tiles");
        log.Events.Should().Equal("deleted:t1", "changed", "updated:t1", "changed");
    }

    [Fact]
    public async Task ARefusedDelete_OnTheKernelsEntry_RestoresTheCatalogCopy()
    {
        var server = new RoutedRestServer()
            .OnJson("GET features", new[] { Pole("p1", "Catalog") })
            .On("DELETE features/p1", HttpStatusCode.Forbidden);
        var provider = await server.ConnectAsync(tenantDomain: null);

        await provider.DeleteAsync("p1");

        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Catalog");
        provider.GetAll().Should().ContainSingle();
    }

    // ── WriteRejected ─────────────────────────────────────────────────────────

    [Fact]
    public async Task WriteRejected_IsRaisedOncePerFailure_WithTheFeatureTheKindAndTheResult_AfterTheRollback()
    {
        var server = new RoutedRestServer().WithFullWriteAccess()
            .OnJson("GET features/p1", Pole("p1", "v1"))
            .On("PUT features/p1", HttpStatusCode.Forbidden, """{"reason":"Outside your scopes."}""");
        var provider = await server.ConnectAsync();
        var fetched = await provider.GetByIdAsync("p1");
        string? nameWhenRaised = null;
        var rejections = new List<FeatureWriteRejectedEventArgs>();
        provider.WriteRejected += (sender, e) =>
        {
            sender.Should().BeSameAs(provider);
            nameWhenRaised = provider.AsSync().GetById(e.FeatureId)?.Properties.Name;
            rejections.Add(e);
        };
        fetched!.Properties.Name = "v2";

        var result = await provider.UpdateAsync(fetched);

        var rejected = rejections.Should().ContainSingle().Subject;
        rejected.FeatureId.Should().Be("p1");
        rejected.Kind.Should().Be(FeatureWriteKind.Update);
        rejected.Result.Should().Be(result);
        nameWhenRaised.Should().Be("v1", "the rollback is done before the rejection is reported");
    }

    [Fact]
    public async Task WriteRejected_IsNotRaised_OnSuccess_NorForAWriteNotSent()
    {
        var server = new RoutedRestServer()
            .WithWriteAccess(new SiloFeatureWriteAccess(Scoped("s1"), FeatureWriteAccess.None))
            .On("POST features", HttpStatusCode.Created);
        var provider = await server.ConnectAsync();
        var rejections = RecordRejections(provider);

        (await provider.AddAsync(Pole("p1", "Allowed"))).Succeeded.Should().BeTrue();
        (await provider.AddAsync(Pole("p2", "Out of scope", scopeId: "s2"))).Outcome.Should().Be(FeatureWriteOutcome.NotAllowed);

        rejections.Should().BeEmpty();
    }

    // ── NotAllowed (silo) ─────────────────────────────────────────────────────

    public static TheoryData<string, FeatureWriteKind, string?> OutOfScopeWrites => new()
    {
        { "edit scoped s1, add s2", FeatureWriteKind.Add, "s2" },
        { "edit scoped s1, add without scope", FeatureWriteKind.Add, null },
        { "edit scoped s1, update s2", FeatureWriteKind.Update, "s2" },
        { "edit scoped s1, update without scope", FeatureWriteKind.Update, null },
    };

    [Theory]
    [MemberData(nameof(OutOfScopeWrites))]
    public async Task AnAddOrUpdate_TheSilosEditAccessDoesntCover_IsNotSent(string scenario, FeatureWriteKind kind, string? scopeId)
    {
        var server = new RoutedRestServer().WithWriteAccess(new SiloFeatureWriteAccess(Scoped("s1"), All));
        var provider = await server.ConnectAsync();
        var sent = server.Sent.Count;
        var log = new FeatureEventLog(provider);
        var rejections = RecordRejections(provider);

        var result = await WriteAsync(provider, kind, Pole("p1", "Out of scope", scopeId));

        result.Outcome.Should().Be(FeatureWriteOutcome.NotAllowed, scenario);
        result.StatusCode.Should().BeNull();
        result.Reason.Should().NotBeNullOrWhiteSpace();
        server.Sent.Should().HaveCount(sent, "nothing reaches the silo");
        log.Events.Should().BeEmpty();
        rejections.Should().BeEmpty();
        provider.AsSync().GetById("p1").Should().BeNull();
    }

    [Fact]
    public async Task ADelete_OfAKnownFeatureOutsideTheDeleteScopes_IsNotSent_AndTheFeatureStays()
    {
        var server = new RoutedRestServer()
            .WithWriteAccess(new SiloFeatureWriteAccess(All, Scoped("s1")))
            .OnJson("GET features/p1", Pole("p1", "Pole 1", scopeId: "s2"));
        var provider = await server.ConnectAsync();
        await provider.GetByIdAsync("p1");
        var sent = server.Sent.Count;
        var log = new FeatureEventLog(provider);

        var result = await provider.DeleteAsync("p1");

        result.Outcome.Should().Be(FeatureWriteOutcome.NotAllowed);
        server.Sent.Should().HaveCount(sent);
        log.Events.Should().BeEmpty();
        provider.AsSync().GetById("p1").Should().NotBeNull();
    }

    [Fact]
    public async Task ADelete_OfAFeatureNotKnownHere_IsSent_WhenAnyDeleteIsGranted()
    {
        var server = new RoutedRestServer()
            .WithWriteAccess(new SiloFeatureWriteAccess(FeatureWriteAccess.None, Scoped("s1")))
            .On("DELETE features/t1", HttpStatusCode.NoContent);
        var provider = await server.ConnectAsync();

        var result = await provider.DeleteAsync("t1");

        result.Succeeded.Should().BeTrue();
        server.Keys.Should().Contain("DELETE features/t1");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADelete_WithoutDeleteAccess_IsNotSent_EvenWithEditAccess(bool known)
    {
        var server = new RoutedRestServer()
            .WithWriteAccess(new SiloFeatureWriteAccess(All, FeatureWriteAccess.None))
            .OnJson("GET features/p1", Pole("p1", "Pole 1"));
        var provider = await server.ConnectAsync();
        if (known) await provider.GetByIdAsync("p1");
        var sent = server.Sent.Count;

        var result = await provider.DeleteAsync("p1");

        result.Outcome.Should().Be(FeatureWriteOutcome.NotAllowed);
        server.Sent.Should().HaveCount(sent);
    }

    [Fact]
    public async Task ASiloWithoutAnyAccess_SendsNoConfirmedWrite()
    {
        var server = new RoutedRestServer().On("GET features/write-access", HttpStatusCode.Forbidden);
        var provider = await server.ConnectAsync();
        var sent = server.Sent.Count;

        foreach (var kind in Enum.GetValues<FeatureWriteKind>())
            (await WriteAsync(provider, kind, Pole("p1", "Pole 1"))).Outcome.Should().Be(FeatureWriteOutcome.NotAllowed);

        server.Sent.Should().HaveCount(sent);
    }

    // ── Cancellation ──────────────────────────────────────────────────────────

    [Fact]
    public async Task TheCallersCancellation_DuringTheSend_RollsBack_AndIsThrown()
    {
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new RoutedRestServer().WithFullWriteAccess()
            .OnJson("GET features/p1", Pole("p1", "v1"))
            .On("PUT features/p1", async (_, ct) =>
            {
                arrived.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return RoutedRestServer.Respond(HttpStatusCode.OK);
            });
        var provider = await server.ConnectAsync();
        var fetched = await provider.GetByIdAsync("p1");
        var rejections = RecordRejections(provider);
        using var cts = new CancellationTokenSource();
        fetched!.Properties.Name = "v2";

        var write = provider.UpdateAsync(fetched, cts.Token);
        await arrived.Task.WaitAsync(EventTimeout);
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("v2", "the write is applied locally while it is sent");
        await cts.CancelAsync();

        var awaited = () => write;
        await awaited.Should().ThrowAsync<OperationCanceledException>();
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("v1");
        rejections.Should().BeEmpty();
    }

    [Fact]
    public async Task TheCallersCancellation_OfAnAdd_WithdrawsIt()
    {
        var server = new RoutedRestServer().WithFullWriteAccess()
            .On("POST features", async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return RoutedRestServer.Respond(HttpStatusCode.OK);
            });
        var provider = await server.ConnectAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var write = () => provider.AddAsync(Pole("p1", "New pole"), cts.Token);

        await write.Should().ThrowAsync<OperationCanceledException>();
        provider.AsSync().GetById("p1").Should().BeNull();
    }

    // ── Synchronous writes on a silo ──────────────────────────────────────────

    [Fact]
    public async Task ASilosSynchronousUpdate_IsSentConfirmed_AndARefusalRollsBackAndIsReported()
    {
        var server = new RoutedRestServer().WithFullWriteAccess()
            .OnJson("GET features/p1", Pole("p1", "v1"))
            .On("PUT features/p1", HttpStatusCode.Forbidden, """{"reason":"Outside your scopes."}""");
        var provider = await server.ConnectAsync();
        var fetched = await provider.GetByIdAsync("p1");
        var rejected = new TaskCompletionSource<FeatureWriteRejectedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.WriteRejected += (_, e) => rejected.TrySetResult(e);
        fetched!.Properties.Name = "v2";

        provider.AsSync().Update(fetched);
        var e = await rejected.Task.WaitAsync(EventTimeout);

        e.FeatureId.Should().Be("p1");
        e.Kind.Should().Be(FeatureWriteKind.Update);
        e.Result.Should().Be(new FeatureWriteResult(FeatureWriteOutcome.Forbidden, 403, "Outside your scopes."));
        server.Sent.Should().ContainSingle(r => r.Key == "PUT features/p1").Which.TenantDomain.Should().Be(RoutedRestServer.Silo);
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("v1");
    }

    [Fact]
    public async Task ASilosSynchronousAdd_IsSent_AndKeptWhenAccepted()
    {
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new RoutedRestServer().WithFullWriteAccess().On("POST features", () =>
        {
            accepted.TrySetResult();
            return RoutedRestServer.Respond(HttpStatusCode.Created);
        });
        var provider = await server.ConnectAsync();
        var rejections = RecordRejections(provider);
        var pole = Pole("p1", "New pole");

        provider.AsSync().Add(pole);
        await accepted.Task.WaitAsync(EventTimeout);

        provider.AsSync().GetById("p1").Should().BeSameAs(pole);
        rejections.Should().BeEmpty();
    }

    [Fact]
    public async Task ASilosSynchronousDelete_IsSent_AndARefusalIsReported()
    {
        var server = new RoutedRestServer().WithFullWriteAccess().On("DELETE features/t1", HttpStatusCode.NotFound);
        var provider = await server.ConnectAsync();
        var rejected = new TaskCompletionSource<FeatureWriteRejectedEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.WriteRejected += (_, e) => rejected.TrySetResult(e);

        provider.AsSync().Delete("t1");
        var e = await rejected.Task.WaitAsync(EventTimeout);

        e.Kind.Should().Be(FeatureWriteKind.Delete);
        e.Result.Outcome.Should().Be(FeatureWriteOutcome.NotFound);
    }

    [Fact]
    public async Task ASilosSynchronousWrites_ItsAccessDoesntCover_AreDropped()
    {
        var server = new RoutedRestServer().WithWriteAccess(new SiloFeatureWriteAccess(Scoped("s1"), FeatureWriteAccess.None));
        var provider = await server.ConnectAsync();
        var sent = server.Sent.Count;
        var log = new FeatureEventLog(provider);

        provider.AsSync().Add(Pole("p1", "Out of scope", scopeId: "s2"));
        provider.AsSync().Update(Pole("p2", "Out of scope", scopeId: "s2"));
        provider.AsSync().Delete("p3");

        server.Sent.Should().HaveCount(sent);
        log.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task ASilosBulkAndCatalogWrites_AreDropped_EvenWithFullAccess()
    {
        var server = new RoutedRestServer().WithFullWriteAccess();
        var provider = await server.ConnectAsync();
        var sent = server.Sent.Count;
        var log = new FeatureEventLog(provider);
        var types = provider.GetAssetTypes().Count;
        var pole = Pole("p1", "Pole 1");

        provider.AddRange([pole]);
        provider.Clear();
        provider.LoadAll([pole]);
        provider.AddAssetType(new AssetType { Name = "x" });
        provider.DeleteAssetType(AssetType.Point.Id);
        provider.AddLayer(new Layer { Name = "l" });
        provider.DeleteLayer(Guid.NewGuid());
        provider.AddLayerRule(new LayerRule { AssetTypeId = AssetType.Point.Id, LayerId = Guid.NewGuid() });
        provider.DeleteLayerRule(Guid.NewGuid());

        server.Sent.Should().HaveCount(sent, "nothing reaches the silo");
        log.Events.Should().BeEmpty();
        provider.GetAll().Should().BeEmpty();
        provider.GetAssetTypes().Should().HaveCount(types);
    }

    // ── Synchronous writes on the kernel's entry (XD01-548) ───────────────────

    [Fact]
    public async Task TheKernelsSynchronousUpdate_OfTheInstanceGetByIdHandedOut_EditedInPlace_RollsBackToTheCatalogVersion_AndIsReported()
    {
        var server = new RoutedRestServer()
            .OnJson("GET features", new[] { Pole("p1", "Catalog") })
            .On("PUT features/p1", HttpStatusCode.Forbidden, """{"reason":"Not in your organization."}""");
        var provider = await server.ConnectAsync(tenantDomain: null);
        var rejected = RejectionOf(provider);
        var log = new FeatureEventLog(provider);
        var held = provider.AsSync().GetById("p1")!;
        held.Properties.Name = "Edited";
        held.Properties.CustomAttributes["status"] = "edited";

        provider.AsSync().Update(held);
        var e = await rejected.WaitAsync(EventTimeout);

        e.FeatureId.Should().Be("p1");
        e.Kind.Should().Be(FeatureWriteKind.Update);
        e.Result.Should().Be(new FeatureWriteResult(FeatureWriteOutcome.Forbidden, 403, "Not in your organization."));
        Parse(server.Sent.Single(r => string.Equals(r.Key, "PUT features/p1", StringComparison.Ordinal)).Body)!.Properties.Name.Should().Be("Edited");
        server.Sent.Should().OnlyContain(r => r.TenantDomain == null);
        server.Keys.Should().NotContain("GET features/write-access").And.NotContain("GET features/p1");
        var restored = provider.AsSync().GetById("p1")!;
        restored.Properties.Name.Should().Be("Catalog");
        restored.Properties.CustomAttributes.Should().NotContainKey("status");
        log.Events.Should().Equal("updated:p1", "changed", "updated:p1", "changed");
    }

    [Fact]
    public async Task TheKernelsSynchronousUpdate_Accepted_IsKept_AndReportsNothing()
    {
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new RoutedRestServer()
            .OnJson("GET features", new[] { Pole("p1", "Catalog") })
            .On("PUT features/p1", () =>
            {
                accepted.TrySetResult();
                return RoutedRestServer.Respond(HttpStatusCode.OK);
            });
        var provider = await server.ConnectAsync(tenantDomain: null);
        var rejections = RecordRejections(provider);
        var log = new FeatureEventLog(provider);
        var held = provider.AsSync().GetById("p1")!;
        held.Properties.Name = "Edited";

        provider.AsSync().Update(held);
        await accepted.Task.WaitAsync(EventTimeout);
        await Task.Delay(200);

        provider.AsSync().GetById("p1").Should().BeSameAs(held);
        held.Properties.Name.Should().Be("Edited");
        log.Events.Should().Equal("updated:p1", "changed");
        rejections.Should().BeEmpty();
    }

    [Fact]
    public async Task TheKernelsSynchronousAdd_Refused_IsWithdrawn_AndReported()
    {
        var server = new RoutedRestServer().On("POST features", HttpStatusCode.Conflict,
            """{"type":"about:blank","title":"Conflict","detail":"A feature with this id exists."}""");
        var provider = await server.ConnectAsync(tenantDomain: null);
        var rejected = RejectionOf(provider);
        var log = new FeatureEventLog(provider);

        provider.AsSync().Add(Pole("n1", "New pole", scopeId: null));
        var e = await rejected.WaitAsync(EventTimeout);

        e.Kind.Should().Be(FeatureWriteKind.Add);
        e.Result.Should().Be(new FeatureWriteResult(FeatureWriteOutcome.Rejected, 409, "A feature with this id exists."));
        provider.AsSync().GetById("n1").Should().BeNull();
        provider.GetAll().Should().BeEmpty();
        log.Events.Should().Equal("added:n1", "changed", "deleted:n1", "changed");
    }

    [Fact]
    public async Task TheKernelsSynchronousAdd_Accepted_IsKept()
    {
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new RoutedRestServer().On("POST features", () =>
        {
            accepted.TrySetResult();
            return RoutedRestServer.Respond(HttpStatusCode.Created);
        });
        var provider = await server.ConnectAsync(tenantDomain: null);
        var rejections = RecordRejections(provider);
        var pole = Pole("n1", "New pole", scopeId: null);

        provider.AsSync().Add(pole);
        await accepted.Task.WaitAsync(EventTimeout);
        await Task.Delay(200);

        provider.AsSync().GetById("n1").Should().BeSameAs(pole);
        rejections.Should().BeEmpty();
    }

    [Fact]
    public async Task TheKernelsSynchronousDelete_Refused_PutsTheCatalogCopyBack_AndIsReported()
    {
        var server = new RoutedRestServer()
            .OnJson("GET features", new[] { Pole("p1", "Catalog") })
            .On("DELETE features/p1", HttpStatusCode.InternalServerError);
        var provider = await server.ConnectAsync(tenantDomain: null);
        var rejected = RejectionOf(provider);
        var log = new FeatureEventLog(provider);

        provider.AsSync().Delete("p1");
        var e = await rejected.WaitAsync(EventTimeout);

        e.Kind.Should().Be(FeatureWriteKind.Delete);
        e.Result.Should().Be(new FeatureWriteResult(FeatureWriteOutcome.Failed, 500, null));
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Catalog");
        log.Events.Should().Equal("deleted:p1", "changed", "updated:p1", "changed");
    }

    [Fact]
    public async Task TheKernelsDelete_OfAFeatureItDoesntHold_Refused_RaisesNoFeatureEvent_ButIsReported()
    {
        var server = new RoutedRestServer().On("DELETE features/x1", HttpStatusCode.NotFound);
        var provider = await server.ConnectAsync(tenantDomain: null);
        var rejected = RejectionOf(provider);
        var log = new FeatureEventLog(provider);

        provider.AsSync().Delete("x1");
        var e = await rejected.WaitAsync(EventTimeout);

        e.Result.Outcome.Should().Be(FeatureWriteOutcome.NotFound);
        server.Keys.Should().NotContain("GET features/x1", "only a silo reads a feature it doesn't hold before deleting it");
        log.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task TheKernelsDelete_OfAFeatureReadById_AnnouncesIt_AndARefusalPutsItBack()
    {
        var server = new RoutedRestServer()
            .OnJson("GET features/t1", Pole("t1", "Since the load"))
            .On("DELETE features/t1", HttpStatusCode.Forbidden);
        var provider = await server.ConnectAsync(tenantDomain: null);
        await provider.GetByIdAsync("t1");
        var log = new FeatureEventLog(provider);

        var result = await provider.DeleteAsync("t1");

        result.Outcome.Should().Be(FeatureWriteOutcome.Forbidden);
        provider.AsSync().GetById("t1")!.Properties.Name.Should().Be("Since the load");
        log.Events.Should().Equal("deleted:t1", "changed", "updated:t1", "changed");
    }

    [Fact]
    public async Task TheKernelsSynchronousUpdate_InFlight_IsNotTakenForTheConfirmedVersion_ByAReadByIdMeanwhile()
    {
        var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = 0;
        var server = new RoutedRestServer()
            .OnJson("GET features", new[] { Pole("p1", "Catalog") })
            .On("PUT features/p1", (_, _) => Interlocked.Increment(ref sent) == 1
                ? release.Task
                : Task.FromResult(RoutedRestServer.Respond(HttpStatusCode.Forbidden)));
        var provider = await server.ConnectAsync(tenantDomain: null);
        var first = provider.UpdateAsync(Pole("p1", "First", scopeId: null));
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("First");
        release.SetResult(RoutedRestServer.Respond(HttpStatusCode.ServiceUnavailable));
        (await first).Outcome.Should().Be(FeatureWriteOutcome.Failed);

        var second = await provider.UpdateAsync(Pole("p1", "Second", scopeId: null));

        second.Outcome.Should().Be(FeatureWriteOutcome.Forbidden);
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Catalog");
    }

    [Fact]
    public async Task TheKernelsBulkLoad_ReplacesTheConfirmedVersions_ARefusedUpdateRollsBackToTheLoadedOne()
    {
        var server = new RoutedRestServer()
            .OnJson("GET features", new[] { Pole("p1", "Catalog") })
            .On("PUT features/p1", HttpStatusCode.Forbidden);
        var provider = await server.ConnectAsync(tenantDomain: null);
        provider.AsSync().GetById("p1");
        provider.LoadAll([Pole("p1", "Loaded", scopeId: null)]);
        var held = provider.AsSync().GetById("p1")!;
        held.Properties.Name = "Edited";

        var result = await provider.UpdateAsync(held);

        result.Outcome.Should().Be(FeatureWriteOutcome.Forbidden);
        provider.AsSync().GetById("p1")!.Properties.Name.Should().Be("Loaded");
    }

    [Fact]
    public async Task TheKernelsBulkAndCatalogWrites_StayFireAndForget()
    {
        var server = new RoutedRestServer();
        var provider = await server.ConnectAsync(tenantDomain: null);
        var rejections = RecordRejections(provider);
        var pole = Pole("p1", "Pole 1", scopeId: null);
        var connect = server.Sent.Count;

        provider.AddRange([pole]);
        provider.LoadAll([pole]);
        provider.AddAssetType(new AssetType { Name = "x" });
        provider.AddLayer(new Layer { Name = "l" });
        provider.AddLayerRule(new LayerRule { AssetTypeId = AssetType.Point.Id, LayerId = Guid.NewGuid() });
        provider.Clear();

        await WaitUntilAsync(() => server.Sent.Count - connect == 6);
        server.Keys.Skip(connect).Should().BeEquivalentTo(
            "POST features/bulk", "POST features/load", "POST asset-types", "POST layers", "POST layer-rules", "DELETE features");
        provider.GetAll().Should().BeEmpty("the unrouted answers (404) roll nothing back");
        rejections.Should().BeEmpty();
    }

    private static Task<FeatureWriteResult> WriteAsync(RestAssetProvider writer, FeatureWriteKind kind, GeoFeature feature) =>
        kind switch
        {
            FeatureWriteKind.Add => writer.AddAsync(feature),
            FeatureWriteKind.Update => writer.UpdateAsync(feature),
            FeatureWriteKind.Delete => writer.DeleteAsync(feature.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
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
