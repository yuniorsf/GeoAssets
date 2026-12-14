using GeoAssets.Identity.Authorization.Models;
using GeoAssets.Identity.Authorization.Repositories;
using GeoAssets.Identity.Authorization.Services;

namespace GeoAssets.Server;

/// <summary>XD01-678: the Invitations and User Claims routes of <see cref="IdentityRestApiExtensions.MapIdentityApi"/>.</summary>
public static partial class IdentityRestApiExtensions
{
    // ── Invitations (XD01-59 Phase 3, XD01-69) ──────────────────────────────

    private static void MapInvitationsApi(IEndpointRouteBuilder routes, string prefix)
    {
        MapInvitationReads(routes, prefix);
        MapInvitationCreate(routes, prefix);
        MapInvitationRevokeAndRedeem(routes, prefix);
    }

    private static void MapInvitationReads(IEndpointRouteBuilder routes, string prefix)
    {
        // Authenticated-only, like rolesync/status — whether invitations are on isn't sensitive,
        // and the admin page that asks already gates its own visibility on users:read.
        routes.MapGet($"{prefix}/invitations/status",
            (IUserInvitationProvider invitationProvider, IInvitationEmailSender invitationEmailSender) =>
                Results.Json(new InvitationStatusDto(
                    invitationProvider is not NullUserInvitationProvider &&
                    invitationEmailSender is not NullInvitationEmailSender), _opts));

        // Authenticated-only, self-service — "is there a Pending invitation for ME", derived
        // from the caller's own AuthorizationContext, never from a client-supplied id (XD01-92).
        // Distinct from the admin list below (users:read): a just-invited caller has no
        // permissions yet by design (XD01-19, no default role granted), so the redirect gate
        // that drives them to /complete-profile (InvitationRedirectGate, XD01-89) can only ever
        // work if checking "my own" invitation doesn't require an admin permission they'll never
        // have. Mirrors the userclaims endpoints' ownership philosophy further below.
        //
        // Always 200, never 404: having no pending invitation is the expected outcome for almost
        // every authenticated caller (anyone not mid-onboarding), not an error — a 404 shows up
        // as a browser-logged network error regardless of how gracefully the client handles it.
        routes.MapGet($"{prefix}/invitations/me", async (
            IPendingInvitationRepository invitationRepo, IGeoAuthorizationService authService, IServiceProvider services,
            CancellationToken ct) =>
        {
            var ctx = await authService.GetAuthorizationContextAsync(ct).ConfigureAwait(false);
            var invitation = await invitationRepo.GetByExternalObjectIdAsync(ctx.User.ExternalObjectId, ct).ConfigureAwait(false);
            return Results.Json(
                invitation is null ? null : (await InvitationsWithNamesAsync([invitation], services, ct).ConfigureAwait(false))[0],
                _opts);
        });

        routes.MapGet($"{prefix}/invitations", async (
            IPendingInvitationRepository invitationRepo, IServiceProvider services, CancellationToken ct) =>
        {
            var invitations = await invitationRepo.GetAllPendingAsync(ct).ConfigureAwait(false);
            return Results.Json(await InvitationsWithNamesAsync(invitations, services, ct).ConfigureAwait(false), _opts);
        }).RequireAuthorization("users:read");
    }

    private static void MapInvitationCreate(IEndpointRouteBuilder routes, string prefix)
    {
        routes.MapPost($"{prefix}/invitations", async (
            InvitationCreateDto dto,
            IUserInvitationProvider invitationProvider,
            IInvitationEmailSender invitationEmailSender,
            IPendingInvitationRepository invitationRepo,
            IGeoAuthorizationService authService,
            TimeProvider timeProvider) =>
        {
            var ctx = await authService.GetAuthorizationContextAsync().ConfigureAwait(false);
            var externalObjectId = await invitationProvider.CreateInvitedAccountAsync(dto.Email, dto.DisplayName).ConfigureAwait(false);

            var invitation = new PendingInvitation
            {
                Email            = dto.Email,
                ExternalObjectId = externalObjectId,
                InvitedByUserId  = ctx.User.Id,
                InvitedAt        = timeProvider.GetUtcNow().UtcDateTime,
                Status           = InvitationStatus.Pending,
            };
            await invitationRepo.AddAsync(invitation).ConfigureAwait(false);
            await invitationRepo.SaveChangesAsync().ConfigureAwait(false);

            // XD01-682: the inviter is the caller, whose name is already at hand.
            var created = ToDto(invitation) with
            {
                InvitedByDisplayName = string.IsNullOrWhiteSpace(ctx.User.DisplayName)
                    ? string.IsNullOrWhiteSpace(ctx.User.Email) ? null : ctx.User.Email
                    : ctx.User.DisplayName,
            };

            // The account and PendingInvitation row above must not be rolled back if the email
            // fails to send — an admin can still see the invitation in the pending list and
            // resend/handle it manually. Surface the partial failure with a distinct status
            // (202, not 201) rather than either losing that the email never went out or failing
            // the whole request and orphaning an already-created provider account.
            try
            {
                await invitationEmailSender.SendInvitationAsync(dto.Email, dto.DisplayName).ConfigureAwait(false);
            }
            catch
            {
                return Results.Json(created, _opts, statusCode: StatusCodes.Status202Accepted);
            }

            return Results.Json(created, _opts, statusCode: StatusCodes.Status201Created);
        }).RequireAuthorization("users:edit");
    }

    private static void MapInvitationRevokeAndRedeem(IEndpointRouteBuilder routes, string prefix)
    {
        routes.MapDelete($"{prefix}/invitations/{{id}}", async (
            Guid id, IPendingInvitationRepository invitationRepo, IUserInvitationProvider invitationProvider) =>
        {
            var invitation = await invitationRepo.GetByIdAsync(id).ConfigureAwait(false);
            if (invitation is null) return Results.NotFound();

            await invitationProvider.RevokeInvitedAccountAsync(invitation.ExternalObjectId).ConfigureAwait(false);

            invitation.Status = InvitationStatus.Revoked;
            await invitationRepo.UpdateAsync(invitation).ConfigureAwait(false);
            await invitationRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        }).RequireAuthorization("users:edit");

        // Authenticated-only — any signed-in user may redeem their own pending invitation.
        // Ownership is proven by matching the caller's own ExternalObjectId (resolved server-side
        // from their auth context) against the invitation's, never by trusting a client-supplied
        // user id. A non-owner (or unknown id) gets 404 either way, so probing ids can't be used
        // to learn whether a given invitation exists.
        routes.MapPost($"{prefix}/invitations/{{id}}/redeem", async (
            Guid id, IPendingInvitationRepository invitationRepo, IGeoAuthorizationService authService,
            TimeProvider timeProvider) =>
        {
            var invitation = await invitationRepo.GetByIdAsync(id).ConfigureAwait(false);
            if (invitation is null) return Results.NotFound();

            var ctx = await authService.GetAuthorizationContextAsync().ConfigureAwait(false);
            if (!string.Equals(invitation.ExternalObjectId, ctx.User.ExternalObjectId, StringComparison.Ordinal))
                return Results.NotFound();

            invitation.Status     = InvitationStatus.Redeemed;
            invitation.RedeemedAt = timeProvider.GetUtcNow().UtcDateTime;
            await invitationRepo.UpdateAsync(invitation).ConfigureAwait(false);
            await invitationRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        });
    }

    // ── User Claims (XD01-59 Phase 3, XD01-87) ──────────────────────────────

    private static void MapUserClaimsApi(IEndpointRouteBuilder routes, string prefix)
    {
        // All authenticated-only, self-service — every check is "is this MY claim", derived
        // from the caller's own AuthorizationContext, never from a client-supplied user id. A
        // claim that exists but isn't the caller's own is indistinguishable from one that
        // doesn't exist at all (404, never 403), mirroring invitations/{id}/redeem's ownership
        // philosophy (XD01-69) so ids can't be probed to learn what belongs to someone else.
        MapUserClaimReads(routes, prefix);
        MapUserClaimWrites(routes, prefix);
    }

    private static void MapUserClaimReads(IEndpointRouteBuilder routes, string prefix)
    {
        routes.MapGet($"{prefix}/userclaims", async (IUserClaimRepository claimRepo, IGeoAuthorizationService authService) =>
        {
            var ctx = await authService.GetAuthorizationContextAsync().ConfigureAwait(false);
            var claims = await claimRepo.GetByUserIdAsync(ctx.User.Id).ConfigureAwait(false);
            return Results.Json(claims.Select(ToDto), _opts);
        });

        routes.MapGet($"{prefix}/userclaims/{{claimType}}", async (
            string claimType, IUserClaimRepository claimRepo, IGeoAuthorizationService authService) =>
        {
            var ctx = await authService.GetAuthorizationContextAsync().ConfigureAwait(false);
            var claim = await claimRepo.GetAsync(ctx.User.Id, claimType).ConfigureAwait(false);
            return claim is null ? Results.NotFound() : Results.Json(ToDto(claim), _opts);
        });
    }

    private static void MapUserClaimWrites(IEndpointRouteBuilder routes, string prefix)
    {
        routes.MapPost($"{prefix}/userclaims", async (
            UserClaimWriteDto dto, IUserClaimRepository claimRepo, IGeoAuthorizationService authService) =>
        {
            var ctx = await authService.GetAuthorizationContextAsync().ConfigureAwait(false);
            var claim = new UserClaim { UserId = ctx.User.Id, Type = dto.Type, Value = dto.Value };

            await claimRepo.AddAsync(claim).ConfigureAwait(false);
            await claimRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.Json(ToDto(claim), _opts, statusCode: StatusCodes.Status201Created);
        });

        routes.MapPut($"{prefix}/userclaims/{{claimId}}", async (
            Guid claimId, UserClaimUpdateDto dto, IUserClaimRepository claimRepo, IGeoAuthorizationService authService) =>
        {
            var claim = await FindOwnClaimAsync(claimRepo, authService, claimId).ConfigureAwait(false);
            if (claim is null) return Results.NotFound();

            claim.Value = dto.Value;
            await claimRepo.UpdateAsync(claim).ConfigureAwait(false);
            await claimRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        });

        routes.MapDelete($"{prefix}/userclaims/{{claimId}}", async (
            Guid claimId, IUserClaimRepository claimRepo, IGeoAuthorizationService authService) =>
        {
            var claim = await FindOwnClaimAsync(claimRepo, authService, claimId).ConfigureAwait(false);
            if (claim is null) return Results.NotFound();

            await claimRepo.RemoveAsync(claimId).ConfigureAwait(false);
            await claimRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        });

        routes.MapDelete($"{prefix}/userclaims", async (IUserClaimRepository claimRepo, IGeoAuthorizationService authService) =>
        {
            var ctx = await authService.GetAuthorizationContextAsync().ConfigureAwait(false);
            await claimRepo.RemoveAllAsync(ctx.User.Id).ConfigureAwait(false);
            await claimRepo.SaveChangesAsync().ConfigureAwait(false);
            return Results.NoContent();
        });
    }

    // GetByUserIdAsync, not a direct by-id lookup — IUserClaimRepository has no "get claim by its
    // own id" method, and filtering the caller's own list this way makes an unowned or unknown
    // claimId equally (and correctly) come back empty, without needing a new repository method.
    private static async Task<UserClaim?> FindOwnClaimAsync(
        IUserClaimRepository claimRepo, IGeoAuthorizationService authService, Guid claimId)
    {
        var ctx = await authService.GetAuthorizationContextAsync().ConfigureAwait(false);
        var claims = await claimRepo.GetByUserIdAsync(ctx.User.Id).ConfigureAwait(false);
        return claims.FirstOrDefault(c => c.Id == claimId);
    }
}
