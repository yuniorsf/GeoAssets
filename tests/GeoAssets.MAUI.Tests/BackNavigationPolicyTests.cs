using FluentAssertions;
using GeoAssets.MAUI.Services.Navigation;
using Xunit;

namespace GeoAssets.MAUI.Tests;

/// <summary>XD01-646: what the Android Back key does — ask on unsaved input, go back within the app, leave only from the root.</summary>
public sealed class BackNavigationPolicyTests
{
    [Theory]
    [InlineData("")]
    [InlineData("/")]
    [InlineData("?project=1")]
    [InlineData("#top")]
    public void OnTheRoot_BackLeavesTheApp(string path)
    {
        BackNavigationPolicy.Decide(path, hasUnsavedInput: false).Should().Be(BackNavigationAction.LeaveApp);
    }

    [Theory]
    [InlineData("field-work")]
    [InlineData("field-work/pole-census/P-1")]
    [InlineData("service-orders?id=7")]
    public void OnAnyOtherPage_BackGoesBackWithinTheApp(string path)
    {
        BackNavigationPolicy.Decide(path, hasUnsavedInput: false).Should().Be(BackNavigationAction.GoBack);
    }

    [Theory]
    [InlineData("field-work/pole-census/P-1")]
    [InlineData("")]
    public void WithUnsavedInput_BackAsksFirst_EvenOnTheRoot(string path)
    {
        BackNavigationPolicy.Decide(path, hasUnsavedInput: true).Should().Be(BackNavigationAction.ConfirmLeave);
    }

    [Fact]
    public void TheGuard_HoldsWhileAnyPageHoldsIt()
    {
        var guard = new UnsavedInputGuard();
        var census = new object();
        var other = new object();

        guard.HasUnsavedInput.Should().BeFalse();
        guard.Hold(census);
        guard.Hold(census);
        guard.Hold(other);
        guard.Release(census);
        guard.HasUnsavedInput.Should().BeTrue("another page still holds input");
        guard.Release(other);
        guard.HasUnsavedInput.Should().BeFalse();
    }

    [Fact]
    public void LeavingAndDiscarding_ReleasesEveryHolder()
    {
        var guard = new UnsavedInputGuard();
        guard.Hold(new object());
        guard.Hold(new object());

        guard.ReleaseAll();

        guard.HasUnsavedInput.Should().BeFalse();
    }
}
