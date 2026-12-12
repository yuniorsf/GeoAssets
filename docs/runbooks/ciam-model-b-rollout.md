# Runbook: CIAM model (b) for NeutralOperator.Server and validated gateway rate limits, per environment (XD01-403)

Use this runbook to configure an environment so that:

- **NeutralOperator.Server runs on its own token audience** (CIAM model (b), XD01-390/397): it accepts tokens issued for the
  NeutralOperator API, and the Web and MAUI clients ask for that API's scope on `/api/v/neutral-operator/**`.
- **The gateway keys rate limits on validated tokens** (XD01-398): it checks a token's signature, issuer and lifetime
  against the CIAM tenant before using the token's claims to pick a rate-limit bucket.

Both are off in the shipped defaults, so a deployment changes nothing until these settings are made. Where each is proven:

| Where | What | Ticket |
|---|---|---|
| Local `deploy/server` stack | Model (b) end to end for the Web client, and validated partitioning | XD01-537 |
| A physical iPhone against the local stack, with NeutralOperator.Server standalone | MAUI sign-in consents to the extra scope; per-route tokens are acquired silently | XD01-403, 2026-12-04 (check 8). It needed the fix of XD01-581: before it, a successful sign-in landed back on the sign-in page. The iOS Simulator can't complete an MSAL sign-in (it ignores the app's keychain entitlements), so this check needs a device. |
| Each deployed environment | This runbook | The pilot's staging and production are new: `release.md` "Go-live setup" configures model (b) from their first deploy, and checks 1–7 run after each first release and are recorded in XD01-217's sign-off record (XD01-572, 2026-12-07). Check 1 also runs in `deploy/helm/smoke.sh` on every release |

The repository is public: client and tenant ids below are placeholders. The real ones are in the tenant and on the Jira
tickets (XD01-403, XD01-537), never in a committed file.

## Prerequisites (once per tenant, not per environment)

These are already done in the GeoAssets CIAM tenant, unless marked otherwise:

1. **NeutralOperator API registration** (XD01-537):
   - Application ID URI `api://<NeutralOperator API client id>` and a delegated `access_as_user` scope.
   - v2 access tokens, so `aud` is the bare client id.
   - The kernel API's user app roles, with the same `value`s (`Administrator`, `ReadOnly`), and the same user assignments
     (see `deploy/server/README.md`, "Roles travel in the token").
   - The Role Sync service principal as an owner.
2. **The Web SPA registration** is granted that scope, with admin consent (XD01-537).
3. **The MAUI native (public-client) registration** is granted that scope and the kernel's, with admin consent. Its
   one redirect URI is `msauth.com.geoassets.app://auth`, which the app uses on Android, iOS and Mac Catalyst alike
   (XD01-573); the platform files already declare its scheme, so no client id goes in any of them. Created
   2026-12-03 (XD01-403): "GeoAssets MAUI (native)", delegated `openid`, `offline_access`, `profile` (MSAL always asks
   for it) and both APIs' `access_as_user`, admin-consented, in the `main-auth` user flow.
   **Also grant it the IpBilling API's `access_as_user`, with admin consent** (XD01-597), where IpBilling.Server validates
   its own audience (XD01-390): MAUI then asks for that scope on `/api/ip-billing/**`, whose IP-billing service orders
   otherwise answer 401.

## Settings per host

| Host | Setting | Value |
|---|---|---|
| Kernel (`GeoAssets.Server`) | `AzureAdCiam__AdditionalAudiences__N` | `<NeutralOperator API client id>`, the `aud` of its v2 tokens. Keeps the IpBilling entry, if any, at its own index. |
| Kernel | `RoleSync__TargetApplicationClientIds__N` | `<NeutralOperator API client id>`, next to the kernel API and Web entries already there. |
| Gateway (each replica) | `AzureAdCiam__Instance`, `AzureAdCiam__TenantId` | `https://<tenant subdomain>.ciamlogin.com/`, `<CIAM tenant id>`: the same values the kernel uses. |
| Gateway behind a load balancer | `RateLimiting__TrustedProxies__N` / `RateLimiting__TrustedNetworks__N` | The balancer's addresses. Without them every caller looks like the balancer to the IP fallback. |
| NeutralOperator.Server | `AzureAdCiam__ClientId` | `<NeutralOperator API client id>`. Instance and tenant are unchanged. |
| Web container (`deploy/web`) | `GEOASSETS_NEUTRAL_OPERATOR_API_SCOPE` | `api://<NeutralOperator API client id>/access_as_user`. Rendered when the container starts: restart it, no rebuild. |
| MAUI build | `GeoAssetsServer:RouteScopes` entry for `/api/v/neutral-operator/` | The same scope. It is embedded at build time from `appsettings.json` or a git-ignored `appsettings.Local.json`, so it ships with a new app build, not a configuration change. |
| MAUI build | `GeoAssetsServer:RouteScopes` entry for `/api/ip-billing/` (XD01-597) | `api://<IpBilling API client id>/access_as_user`, the IpBilling API's scope (the Web's `GEOASSETS_IPBILLING_API_SCOPE`). Embedded at build time the same way; set it in `appsettings.Local.json` at the entry's index (1). Blank, the shipped default, changes nothing. |

## Order

**Gateway partitioning** is independent of everything else: set the gateway's two settings at any time, on every replica.
It only changes which bucket a request is counted in; it never rejects a request.

**Model (b)** depends on which situation the environment is in:

- **A new environment** (no traffic yet). Make every setting in the table before the first sign-in. The order doesn't
  matter.
- **A live environment on model (a)**, where NeutralOperator.Server's `ClientId` is the kernel's API:
  1. **Kernel first.** Add `AdditionalAudiences` and the role-sync target, restart, and check that the kernel still
     answers. This only widens what the kernel accepts.
  2. **Then NeutralOperator.Server's `ClientId` and the Web container's scope, in one deploy.** NeutralOperator.Server
     accepts only its own audience: it has no `AdditionalAudiences` (`EntraCiamServerAuthenticationProvider`). So
     between those two changes every `/api/v/neutral-operator/**` call is 401. Users who are already signed in keep
     their cached tokens, so they also need a fresh sign-in or token.
  3. **Do not do step 2 while MAUI builds that send the kernel's scope on these routes are installed.** Those apps keep
     sending kernel-audience tokens until they update, and NeutralOperator.Server would reject them. Ship the MAUI build
     with the route scope first, and wait until the old installs are gone. The other way is to make NeutralOperator.Server
     accept both audiences, a code change that no ticket tracks.
  4. **The MAUI build** with the route scope comes last in a new environment and first in a live one (step 3).

**Rollback** runs in reverse:

1. The clients' scope goes back to blank: the Web container's variable, and the previous MAUI build.
2. NeutralOperator.Server's `ClientId` goes back to the kernel's API. Steps 1 and 2 go in one deploy, as in the switch.
3. Then remove the kernel's extra audience.

## Checks

Run them in the order below once the settings are made. Each check names what it proves.

| # | Check | Expect |
|---|---|---|
| 1 | Gateway startup log | **No** "Token validation is not configured (AzureAdCiam:Instance and AzureAdCiam:TenantId …)" warning. Automated: `deploy/helm/smoke.sh` fails a release whose gateway pods logged it (XD01-572). |
| 2 | Signed-in traffic through the gateway | `geoassets.gateway.rate_limit_partition` counts with `validation=valid` (`source=sub`, or `org` when an organization claim is configured). |
| 3 | Anonymous tile request (`/tiles/**`, `/wms` with no token) | `validation=absent`, `source=ip`. The kernel itself still answers 401 for want of `features:read`. |
| 4 | A request with a deliberately expired token | `validation=invalid`, `source=ip`. The gateway still forwards it, so the backend answers it (401 from the kernel). Nothing is rejected at the gateway for its token. |
| 5 | Web, signed in: open the NeutralOperator order pages | They load. In the browser's network tab, the `Authorization` token on `/api/v/neutral-operator/**` decodes to `aud` = the NeutralOperator API client id; on every other `/api/**` call, to the kernel API. |
| 6 | NeutralOperator.Server log | No `kernel.token-rejected` (502) Error. If there is one, it names the `aud` to add to the kernel's `AdditionalAudiences`. |
| 7 | A permission-gated NeutralOperator action | Allowed for an `Administrator`. A 403 for a signed-in admin means the NeutralOperator API lacks the role assignment: see "Roles travel in the token". |
| 8 | MAUI build, signed in: the service orders page lists NeutralOperator orders | Debug builds, run with a debugger attached (the Debug log provider writes nothing otherwise), log `Bearer token attached to '/api/v/neutral-operator/…': requested scope 'api://<NeutralOperator API client id>/access_as_user'` (`MsalAuthorizationHandler`), and the kernel's scope on every other path. There is no "Silent token acquisition failed" warning. |

## Symptoms

| Symptom | Cause | Fix |
|---|---|---|
| `/api/v/neutral-operator/**` answers 401 | NeutralOperator.Server's `ClientId` and the client's scope disagree | Align them (Order, step 2). |
| 502 `kernel.token-rejected` from NeutralOperator.Server | The kernel lacks the NeutralOperator audience | Add it to `AzureAdCiam__AdditionalAudiences__N` and restart the kernel. |
| 403 on every NeutralOperator permission check | The token carries no `roles`: the NeutralOperator API has no role assignments | Assign the roles, or add the API to the role-sync targets. Then get a fresh token. |
| Sign-in fails with `AADSTS500011` | The client's scope names a registration the tenant doesn't have | Fix the scope's client id. |
| The gateway still logs the startup warning | `AzureAdCiam__Instance`/`TenantId` are not set on that replica | Set them on every replica. |
| Every caller shares one bucket behind a load balancer | The balancer is not trusted | Set `RateLimiting__TrustedProxies`/`TrustedNetworks`. |

See also:

- `deploy/neutral-operator/README.md`, "Token audiences".
- `deploy/server/README.md`, "Token audiences of the vertical hosts" and "The gateway".
- `deploy/web/README.md`, "Sign-in and API scopes".
- `docs/perf/gateway-rate-limits.md`.
