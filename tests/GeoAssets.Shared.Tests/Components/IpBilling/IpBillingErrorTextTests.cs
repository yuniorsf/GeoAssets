using FluentAssertions;
using GeoAssets.IpBilling.UI.Components;
using GeoAssets.Shared.Tests.Components.ServiceOrders;
using GeoAssets.Shared.Tests.TestSupport;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.IpBilling;

/// <summary>
/// XD01-686: <see cref="IpBillingErrorText"/> — the one place the IP-billing screens turn an exception into the text of
/// their error banner: a <see cref="KeyNotFoundException"/> is the localized not-found text, any other message keeps its
/// words with each 36-character GUID shortened to <c>#</c> + its first eight characters.
/// </summary>
public sealed class IpBillingErrorTextTests
{
    public const string NotFoundKey = "ipBilling.errors.notFound";

    private const string OrderId = "5f0c9d2e-8a41-4b7e-9c3d-1e2f3a4b5c6d";
    private const string OtherId = "A1B2C3D4-E5F6-4A7B-8C9D-0E1F2A3B4C5D";

    [Fact]
    public void TheNotFoundKey_IsTheContractsKey()
    {
        IpBillingErrorText.NotFoundKey.Should().Be(NotFoundKey);
    }

    [Fact]
    public void Sanitize_ShortensEveryGuid_AndKeepsTheRestOfTheMessage()
    {
        var text = IpBillingErrorText.Sanitize($"Order '{OrderId}' is locked by run {OtherId}.");

        text.Should().Contain("#5f0c9d2e").And.Contain("is locked by run").And.Contain("Order '");
        text.Should().ContainEquivalentOf("#a1b2c3d4");
        VisibleTextAssertions.HasRawGuid(text).Should().BeFalse();
    }

    [Fact]
    public void Sanitize_AMessageWithoutGuids_IsUnchanged()
    {
        IpBillingErrorText.Sanitize("Planilha inválida: coluna A vazia.").Should().Be("Planilha inválida: coluna A vazia.");
    }

    [Fact]
    public void Sanitize_ABraceOrBareGuid_IsShortenedToo()
    {
        var text = IpBillingErrorText.Sanitize($"{{{OrderId}}} and {OrderId}");

        VisibleTextAssertions.HasRawGuid(text).Should().BeFalse();
        text.Should().Contain("#5f0c9d2e");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Sanitize_NoMessage_IsEmpty(string? message)
    {
        IpBillingErrorText.Sanitize(message).Should().BeEmpty();
    }

    [Fact]
    public void ForException_AKeyNotFoundException_IsTheLocalizedNotFoundText()
    {
        var text = IpBillingErrorText.ForException(new KeyNotFoundException($"ServiceOrder '{OrderId}' was not found."), new ArgsKeyLocalizer());

        text.Should().Contain(NotFoundKey);
        text.Should().NotContain("was not found");
        VisibleTextAssertions.HasRawGuid(text).Should().BeFalse();
    }

    [Fact]
    public void ForException_AnyOtherException_IsItsSanitizedMessage()
    {
        var text = IpBillingErrorText.ForException(new InvalidOperationException($"Order '{OrderId}' is locked."), new ArgsKeyLocalizer());

        text.Should().Contain("#5f0c9d2e").And.Contain("is locked");
        VisibleTextAssertions.HasRawGuid(text).Should().BeFalse();
    }

    [Fact]
    public void ForException_AnHttp404_IsTheLocalizedNotFoundTextToo()
    {
        var text = IpBillingErrorText.ForException(
            new HttpRequestException($"Response status code does not indicate success: 404 ({OrderId}).", null, System.Net.HttpStatusCode.NotFound),
            new ArgsKeyLocalizer());

        text.Should().Be(NotFoundKey);
    }

    [Fact]
    public void ForException_AnotherHttpFailure_IsItsSanitizedMessage()
    {
        var text = IpBillingErrorText.ForException(
            new HttpRequestException($"Order {OrderId} conflicts.", null, System.Net.HttpStatusCode.Conflict),
            new ArgsKeyLocalizer());

        text.Should().Be("Order #5f0c9d2e conflicts.");
    }

    [Fact]
    public void ForException_NullArguments_Throw()
    {
        var forNullException = () => IpBillingErrorText.ForException(null!, new ArgsKeyLocalizer());
        var forNullLocalizer = () => IpBillingErrorText.ForException(new InvalidOperationException("x"), null!);

        forNullException.Should().Throw<ArgumentNullException>();
        forNullLocalizer.Should().Throw<ArgumentNullException>();
    }
}
