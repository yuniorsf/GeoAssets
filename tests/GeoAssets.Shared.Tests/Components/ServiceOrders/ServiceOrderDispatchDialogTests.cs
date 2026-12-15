using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using GeoAssets.Core.Localization;
using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Shared.Components.ServiceOrders;
using GeoAssets.Shared.Tests.Components.Admin;
using GeoAssets.Shared.Tests.TestSupport;
using GeoAssets.Workflow.Orders;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GeoAssets.Shared.Tests.Components.ServiceOrders;

/// <summary>
/// XD01-684 — <see cref="ServiceOrderDispatchDialog"/> picks the recipient by name from the host's identity repositories
/// (each optional), sends the picked id unchanged through the same <c>OnConfirm</c>, and keeps typing the id by hand as an
/// explicit switch — the only way when there is no repository, it lists nobody or it fails.
/// </summary>
public sealed class ServiceOrderDispatchDialogTests : BunitContext
{
    private static readonly DateTime Created = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly AppUser Zoe = new() { Id = new("d1e2f3a4-b5c6-4d7e-8f90-a1b2c3d4e5f6"), DisplayName = "Zoe Field", Email = "zoe@coelba.test", CreatedAt = Created };
    private static readonly AppUser Ana = new() { Id = new("e2f3a4b5-c6d7-4e8f-90a1-b2c3d4e5f6a7"), DisplayName = "Ana Planner", Email = "ana@coelba.test", CreatedAt = Created };
    private static readonly AppUser Unnamed = new() { Id = new("f3a4b5c6-d7e8-4f90-a1b2-c3d4e5f6a7b8"), DisplayName = " ", Email = "nobody@coelba.test", CreatedAt = Created };
    private static readonly AppGroup Linemen = new() { Id = new("a4b5c6d7-e8f9-4a0b-8c1d-2e3f4a5b6c7d"), Name = "Linemen", CreatedAt = Created };
    private static readonly Organization Bimbo = new() { Id = new("b5c6d7e8-f9a0-4b1c-9d2e-3f4a5b6c7d8e"), Name = "BIMBO", CreatedAt = Created };

    private readonly List<(string TargetId, DispatchTargetType TargetType, string? Note)> _confirmed = [];

    public ServiceOrderDispatchDialogTests()
    {
        Services.AddSingleton<IJsonStringLocalizer>(new ArgsKeyLocalizer());
        Services.AddIdBadgeServices();
    }

    private void WithRepositories()
    {
        Services.AddSingleton<IUserRepository>(new DispatchUsers(Zoe, Ana, Unnamed));
        Services.AddSingleton<IGroupRepository>(new DispatchGroups(Linemen));
        Services.AddSingleton<IOrganizationRepository>(new FixedOrganizationRepository(Bimbo));
    }

    private IRenderedComponent<ServiceOrderDispatchDialog> RenderDialog() =>
        Render<ServiceOrderDispatchDialog>(p => p
            .Add(c => c.Visible, true)
            .Add(c => c.OnConfirm, EventCallback.Factory.Create<(string, DispatchTargetType, string?)>(this, r => _confirmed.Add(r))));

    private static IElement Confirm(IRenderedComponent<ServiceOrderDispatchDialog> cut) => cut.Find(".dialog-actions button.btn-primary");

    private static IReadOnlyList<(string? Value, string Label)> Candidates(IRenderedComponent<ServiceOrderDispatchDialog> cut) =>
        [.. cut.FindAll("select#order-dispatch-target option")
            .Where(o => !string.IsNullOrEmpty(o.GetAttribute("value")))
            .Select(o => (o.GetAttribute("value"), o.TextContent.Trim()))];

    [Fact]
    public void Users_ArePickedByName_TheEmailStandingInForABlankName_TheValueBeingTheId()
    {
        WithRepositories();

        var cut = RenderDialog();

        cut.Find("#order-dispatch-target").TagName.Should().BeEquivalentTo("select");
        Candidates(cut).Should().Equal(
            (Ana.Id.ToString(), "Ana Planner"),
            (Unnamed.Id.ToString(), "nobody@coelba.test"),
            (Zoe.Id.ToString(), "Zoe Field"));
        cut.Find("select#order-dispatch-target option").TextContent.Should().Be("serviceOrders.dispatch.pickPlaceholder");
        cut.ShouldShowNoRawGuid();
        cut.Find("#order-dispatch-manual").HasAttribute("checked").Should().BeFalse("picking is the default when there is someone to pick");
    }

    [Theory]
    [InlineData(DispatchTargetType.Group, "Linemen")]
    [InlineData(DispatchTargetType.Organization, "BIMBO")]
    public void ChangingTheKind_OffersThatKindsRecipientsByName(DispatchTargetType targetType, string expected)
    {
        WithRepositories();
        var cut = RenderDialog();

        cut.Find("#order-dispatch-target-type").Change(targetType.ToString());

        Candidates(cut).Select(c => c.Label).Should().Equal(expected);
        cut.ShouldShowNoRawGuid();
    }

    [Fact]
    public void ConfirmStaysDisabled_UntilARecipientIsPicked_ThenSendsItsIdUnchanged()
    {
        WithRepositories();
        var cut = RenderDialog();

        Confirm(cut).HasAttribute("disabled").Should().BeTrue();
        cut.Find("#order-dispatch-target-type").Change(nameof(DispatchTargetType.Organization));
        cut.Find("#order-dispatch-target").Change(Bimbo.Id.ToString());
        cut.Find("#order-dispatch-note").Change("Crew B");
        Confirm(cut).HasAttribute("disabled").Should().BeFalse();

        Confirm(cut).Click();

        _confirmed.Should().Equal((Bimbo.Id.ToString(), DispatchTargetType.Organization, "Crew B"));
    }

    [Fact]
    public void TheManualSwitch_ShowsTheTextInput_WhoseIdIsSentAsTyped()
    {
        WithRepositories();
        var cut = RenderDialog();

        cut.Find("#order-dispatch-manual").Change(true);

        var input = cut.Find("#order-dispatch-target");
        input.TagName.Should().BeEquivalentTo("input");
        cut.FindAll("select#order-dispatch-target").Should().BeEmpty();
        input.Change("agent:triage-7");
        Confirm(cut).Click();

        _confirmed.Should().Equal(("agent:triage-7", DispatchTargetType.User, (string?)null));
    }

    [Fact]
    public void WithoutRepositories_TheIdIsTypedByHand_ByDefault()
    {
        var cut = RenderDialog();

        cut.Find("#order-dispatch-target").TagName.Should().BeEquivalentTo("input");
        cut.Find("#order-dispatch-manual").HasAttribute("checked").Should().BeTrue();
        cut.FindAll(".order-dispatch-no-candidates").Should().BeEmpty("there is no source to have found nobody in");

        cut.Find("#order-dispatch-target").Change("3f2504e0-4f89-11d3-9a0c-0305e82c3301");
        Confirm(cut).Click();

        _confirmed.Should().Equal(("3f2504e0-4f89-11d3-9a0c-0305e82c3301", DispatchTargetType.User, (string?)null));
    }

    [Fact]
    public void ARepositoryListingNobody_SaysSo_AndFallsBackToTypingTheId()
    {
        Services.AddSingleton<IUserRepository>(new DispatchUsers());

        var cut = RenderDialog();

        cut.Find(".order-dispatch-no-candidates").TextContent.Should().Be("serviceOrders.dispatch.noCandidates");
        cut.Find("#order-dispatch-target").TagName.Should().BeEquivalentTo("input");
    }

    [Fact]
    public void AFailingRepository_SaysSo_AndFallsBackToTypingTheId()
    {
        Services.AddSingleton<IUserRepository>(new DispatchUsers { Failure = new HttpRequestException("down") });

        var cut = RenderDialog();

        cut.Find(".order-dispatch-load-failed").TextContent.Should().Be("serviceOrders.dispatch.loadFailed");
        cut.Find("#order-dispatch-target").TagName.Should().BeEquivalentTo("input");
    }

    /// <summary>The users the dialog offers; every other member is unused.</summary>
    private sealed class DispatchUsers(params AppUser[] users) : IUserRepository
    {
        public Exception? Failure { get; init; }

        public Task<IReadOnlyList<AppUser>> GetAllAsync(CancellationToken ct = default) =>
            Failure is not null ? Task.FromException<IReadOnlyList<AppUser>>(Failure) : Task.FromResult<IReadOnlyList<AppUser>>(users);

        public Task<AppUser?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AppUser?> GetByExternalObjectIdAsync(string oid, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AppUser?> GetByEmailAsync(string email, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AppUser>> GetByRoleAsync(string roleName, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AppUser>> GetByOrganizationAsync(Guid organizationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AppRole>> GetRolesAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AppPermission>> GetEffectivePermissionsAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(AppUser user, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(AppUser user, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AssignRoleAsync(Guid userId, Guid roleId, string? assignedBy = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RemoveRoleAsync(Guid userId, Guid roleId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AssignRoleOnOrganizationAsync(Guid userId, Guid roleId, Guid organizationId, string? assignedBy = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RemoveRoleOnOrganizationAsync(Guid userId, Guid roleId, Guid organizationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserRole>> GetScopedRoleAssignmentsAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<UserRole>> GetRoleAssignmentsOnOrganizationAsync(Guid organizationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>The groups the dialog offers; every other member is unused.</summary>
    private sealed class DispatchGroups(params AppGroup[] groups) : IGroupRepository
    {
        public Task<IReadOnlyList<AppGroup>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AppGroup>>(groups);

        public Task<AppGroup?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AppGroup>> GetByOrganizationAsync(Guid organizationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AppGroup>> GetGroupsForUserAsync(Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<AppUser>> GetMembersAsync(Guid groupId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddAsync(AppGroup group, CancellationToken ct = default) => throw new NotSupportedException();
        public Task UpdateAsync(AppGroup group, CancellationToken ct = default) => throw new NotSupportedException();
        public Task AddMemberAsync(Guid groupId, Guid userId, string? addedBy = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RemoveMemberAsync(Guid groupId, Guid userId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SaveChangesAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
