using FluentAssertions;
using GeoAssets.Core.Models;
using Xunit;

namespace GeoAssets.Core.Tests.Models;

/// <summary>
/// XD01-494 — <see cref="FeatureWriteResult"/>: the answer to a confirmed feature write. <see cref="FeatureWriteResult.Success"/>
/// is a succeeded result with neither status nor reason; <see cref="FeatureWriteResult.Succeeded"/> is true only for
/// <see cref="FeatureWriteOutcome.Succeeded"/>, whatever status or reason it carries.
/// </summary>
public class FeatureWriteResultTests
{
    [Fact]
    public void Success_IsSucceeded_WithoutStatusOrReason()
    {
        FeatureWriteResult.Success.Outcome.Should().Be(FeatureWriteOutcome.Succeeded);
        FeatureWriteResult.Success.StatusCode.Should().BeNull();
        FeatureWriteResult.Success.Reason.Should().BeNull();
        FeatureWriteResult.Success.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Success_IsOneInstance_AndEqualToAnySucceededResultWithoutStatusOrReason()
    {
        FeatureWriteResult.Success.Should().BeSameAs(FeatureWriteResult.Success);
        new FeatureWriteResult(FeatureWriteOutcome.Succeeded).Should().Be(FeatureWriteResult.Success);
    }

    [Fact]
    public void ASucceededOutcome_WithAStatus_IsStillSucceeded()
    {
        new FeatureWriteResult(FeatureWriteOutcome.Succeeded, 201).Succeeded.Should().BeTrue();
    }

    [Theory]
    [InlineData(FeatureWriteOutcome.NotAllowed, null, "You are not allowed to make this change on this silo.")]
    [InlineData(FeatureWriteOutcome.Forbidden, 403, "Outside your scopes.")]
    [InlineData(FeatureWriteOutcome.NotFound, 404, null)]
    [InlineData(FeatureWriteOutcome.Rejected, 400, "Invalid geometry")]
    [InlineData(FeatureWriteOutcome.Failed, 500, null)]
    [InlineData(FeatureWriteOutcome.Failed, null, "The server could not be reached.")]
    [InlineData(FeatureWriteOutcome.NotSent, null, null)]
    public void EveryOtherOutcome_IsNotSucceeded_AndKeepsItsStatusAndReason(FeatureWriteOutcome outcome, int? status, string? reason)
    {
        var result = new FeatureWriteResult(outcome, status, reason);

        result.Succeeded.Should().BeFalse();
        result.Outcome.Should().Be(outcome);
        result.StatusCode.Should().Be(status);
        result.Reason.Should().Be(reason);
    }

    [Fact]
    public void Results_AreComparedByValue()
    {
        new FeatureWriteResult(FeatureWriteOutcome.Forbidden, 403, "No.")
            .Should().Be(new FeatureWriteResult(FeatureWriteOutcome.Forbidden, 403, "No."))
            .And.NotBe(new FeatureWriteResult(FeatureWriteOutcome.Forbidden, 403, "Other."));
    }

    [Fact]
    public void TheRejectionEventArgs_CarryTheFeatureTheKindAndTheResult()
    {
        var result = new FeatureWriteResult(FeatureWriteOutcome.Rejected, 400, "Invalid geometry");

        var args = new FeatureWriteRejectedEventArgs("p1", FeatureWriteKind.Update, result);

        args.FeatureId.Should().Be("p1");
        args.Kind.Should().Be(FeatureWriteKind.Update);
        args.Result.Should().BeSameAs(result);
    }
}
