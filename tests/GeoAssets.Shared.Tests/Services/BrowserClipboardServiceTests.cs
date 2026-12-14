using Bunit;
using FluentAssertions;
using GeoAssets.Shared.Services;
using Microsoft.JSInterop;
using Xunit;

namespace GeoAssets.Shared.Tests.Services;

/// <summary>
/// XD01-681 — <see cref="BrowserClipboardService"/>: <c>GeoAssets.copyText</c> with the text and the caller's token, its
/// answer returned; nothing to copy is <see langword="false"/> without a JS call; a JS failure or a lost circuit is
/// <see langword="false"/>; a cancellation reaches the caller.
/// </summary>
public sealed class BrowserClipboardServiceTests : BunitContext
{
    private const string Id = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    private BrowserClipboardService Service => new(JSInterop.JSRuntime);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CopyTextAsync_ReturnsWhatTheBrowserAnswered(bool answer)
    {
        JSInterop.Setup<bool>("GeoAssets.copyText", Id).SetResult(answer);

        (await Service.CopyTextAsync(Id)).Should().Be(answer);
    }

    [Fact]
    public async Task CopyTextAsync_SendsTheWholeText_WithTheCallersToken()
    {
        JSInterop.Setup<bool>("GeoAssets.copyText", Id).SetResult(true);
        using var cts = new CancellationTokenSource();

        await Service.CopyTextAsync(Id, cts.Token);

        var invocation = JSInterop.Invocations["GeoAssets.copyText"].Should().ContainSingle().Subject;
        invocation.Arguments.Should().Equal(Id);
        invocation.CancellationToken.Should().Be(cts.Token);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task CopyTextAsync_OfNothing_IsFalse_WithoutCallingTheBrowser(string? text)
    {
        (await Service.CopyTextAsync(text!)).Should().BeFalse();

        JSInterop.Invocations.Should().BeEmpty("strict mode would have thrown on an unplanned call anyway");
    }

    [Fact]
    public async Task CopyTextAsync_WhenTheScriptFails_IsFalse()
    {
        JSInterop.Setup<bool>("GeoAssets.copyText", Id).SetException(new JSException("clipboard denied"));

        (await Service.CopyTextAsync(Id)).Should().BeFalse();
    }

    [Fact]
    public async Task CopyTextAsync_WhenTheCircuitIsGone_IsFalse()
    {
        JSInterop.Setup<bool>("GeoAssets.copyText", Id).SetException(new JSDisconnectedException("gone"));

        (await Service.CopyTextAsync(Id)).Should().BeFalse();
    }

    [Fact]
    public Task CopyTextAsync_WhenCancelled_Throws()
    {
        JSInterop.Setup<bool>("GeoAssets.copyText", Id).SetCanceled();

        var copy = () => Service.CopyTextAsync(Id);

        return copy.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public Task CopyTextAsync_OtherFailures_ReachTheCaller()
    {
        JSInterop.Setup<bool>("GeoAssets.copyText", Id).SetException(new InvalidOperationException("boom"));

        var copy = () => Service.CopyTextAsync(Id);

        return copy.Should().ThrowAsync<InvalidOperationException>();
    }
}
