# XD01-496 — Permission-gated feature editing on a distributor silo: verification report

**Epic:** XD01-491 (silo feature editing) · **Children verified:** XD01-492 (one caller organization), XD01-493
(silo feature writes), XD01-494 (REST confirmed writes), XD01-495 (map editing in the UI) · **Date:** 2026-11-30

## Summary

Every scenario in XD01-496's matrix is covered by an automated test that passes. The owning organization's path was
also exercised live against the local COELBA silo through the gateway and the Web app in MapLibre mode. One gap, the
contractor's map view, is outside the epic's scope; see *Known gaps*.

| # | Scenario | Result | Evidence |
|---|---|---|---|
| 1a | Owning-org member, MapLibre: select → hydrate → edit/create/delete → `{v}` advances | Pass | Live run below; tests (§1) |
| 1b | Owning-org member, Leaflet: writes over `features/bounds` pages | Pass (tests only) | §1. Silos are drawn in MapLibre only (XD01-489), but the write path is the same `RestAssetProvider` |
| 2a | Contractor, unscoped grant: create/edit, row keeps COELBA's organization | Pass | §2 |
| 2b | Contractor, scoped grant: inside scope ok; outside `403`, UI rolls back and says why | Pass | §2 |
| 3a | No `features:edit` / no caller organization: UI read-only, direct writes `403` | Pass | §3 |
| 3b | Foreign-org user without a grant: direct writes `403` | Pass | §3 |
| 4a | A COELBA write never moves the kernel's or CEMAR's tiles | Pass | Live run below; `A_silo_write_moves_only_the_owning_organizations_tile_version` |
| 4b | Shared kernel (no `SiloOrganizationId`) edits `Guid.Empty` rows as before | Pass | `NoSiloTenancyFeatureWritesTests` |

## Live run: COELBA owning-org member (MapLibre)

- **Environment.** Local `deploy/server` stack plus `deploy/distributor-silo` for COELBA (`:8180`) and CEMAR
  (`:8181`), the gateway on `:8090`, and the Web app on `:8081` in MapLibre mode, all built from `develop` at
  `570e2bf1`.
- **Caller.** The signed-in Web user, a member of COELBA in the COELBA silo's identity database. COELBA's
  `SILO_ORGANIZATION_ID` is `dac0be00-5d01-4bab-b499-8a9f000154d2`.
- **Requests.** Writes went to the gateway's `/api/geoassets/features` with `X-Tenant-Domain: coelba.local`.
- **Tile versions.** Read from each style's tile URLs:
  - the kernel's `/tiles/style.json`;
  - `/silos/coelba.local/tiles/style.json`;
  - `/silos/cemar.local/tiles/style.json`.

| Step | Request | Status | Kernel `{v}` | COELBA `{v}` | CEMAR `{v}` |
|---|---|---|---|---|---|
| Before | — | — | `…-11.0` | `…-11.0` | `…-8.0` |
| Write access | `GET features/write-access` | `200` `{edit: granted, unscoped; delete: granted, unscoped}` | | | |
| Create a temporary point | `POST features` | `201` | `…-11.0` | `…-11.1` | `…-8.0` |
| Edit its name | `PUT features/{id}` | `204` | `…-11.0` | `…-11.2` | `…-8.0` |
| Read it back | `GET features/{id}` | `200` (edited name, `organizationId` = COELBA) | | | |
| Delete it | `DELETE features/{id}` | `204` | `…-11.0` | `…-11.3` | `…-8.0` |
| Read it back | `GET features/{id}` | `404` | | | |

The client sent `organizationId: Guid.Empty`. The silo stamped the stored `geo_entity` row with
`OrganizationId = dac0be00-…` (COELBA), checked in `geoassets_coelba`. After the delete the row count is 0, and the
COELBA server logged no errors.

**UI checks, with COELBA as the active entry:**
- The draw toolbar is shown.
- Clicking the temporary point, which exists only in COELBA's tiles and is not held by the entry, opened *Editar
  activo*. The form showed the feature read by id (`FeatureEditing.FindAsync` → `IRemoteFeatureReader`), with the
  edited name and an enabled *Guardar*.

**Other observations:**
- The same account is also granted write access on `cemar.local`. This is expected: each silo has its own identity
  database, and the account is CEMAR's member in CEMAR's.
- The kernel's version did not move on any COELBA write. Neither did CEMAR's.

## Automated coverage

All tests listed here pass on this branch.

### §1 Owning-organization member

- **`SiloFeatureWritesEndpointTests`**, kernel host with `SiloTenancy` over PostGIS/Testcontainers:
  - `Member_WithEditAndDelete_CreatesUpdatesAndDeletes_AsTheSiloOrganization`;
  - `Member_CreatingAFeatureNamingAnotherOrganization_IsStillStampedWithTheSilo`;
  - `Member_AWrite_AdvancesTheSilosTileVersion`;
  - `A_silo_write_moves_only_the_owning_organizations_tile_version` (XD01-496: the owning organization's `{v}` moves,
    while a neighbour organization's and the shared scope's stay put);
  - `Member_UnknownId_Is404OnUpdateAndDelete`;
  - the `WriteAccess_Member*` cases.
- **`RestAssetProviderConfirmedWritesTests`**, the client's write path in either render mode:
  - `AddAsync_PostsTheFeature_WithTheSilosHeader_AndKeepsIt`;
  - `UpdateAsync_PutsTheFeatureAtItsEscapedId`;
  - `DeleteAsync_*`;
  - `ASilosSynchronous*`, covering the Leaflet editor's synchronous calls.
- **`RestAssetProviderSiloWriteAccessTests`**: `ASilosEntry_ReadsItsWriteAccessAtConnect_WithTheSilosHeader`,
  `EditOrDelete_AddsInteractiveEditing_ButNeverVectorImport`.
- **`HybridLodMapLayerRendererSiloTests`**: a selected tile-only silo feature is hydrated, drawn as the overlay and
  its tile copy hidden; a silo write asks its style for a re-read (`NotifyTileWrite`); the silo's tiles are shown as
  editable only when an entry declares `InteractiveEditing`.
- **`MapInteropServiceTileLayerTests`** and `tests/js/geoassets.maplibre.test.mjs` (`tileSetReadOnly`): `editable`
  reaches the JS as `readOnly = !editable`, and a silo's re-read follows `WriteRefreshDelay`.

### §2 Contractor with an `OrganizationGrant`

- **`SiloFeatureWritesEndpointTests`:**
  - `Contractor_WithAnUnscopedGrant_CreatesAndUpdates_StampedWithTheSiloNeverItsOwn`;
  - `Contractor_ThroughAScopedRoleGrant_WritesWithThePermissionHeldOnTheSiloOnly`;
  - `Contractor_ThroughAScopedRoleGrant_WithThePermissionOnlyAtHome_IsRefused`;
  - `Contractor_WithAScopedGrant_CreatesOnlyInItsScope`;
  - `Contractor_WithAScopedGrant_UpdatesAndDeletesInItsScope`;
  - `Contractor_WithAScopedGrant_CannotMoveAFeatureOutOfItsScope`;
  - `Contractor_WithAScopedGrant_IsRefusedUpdateAndDeleteOutOfItsScope`;
  - `Contractor_WithAGrantThatDoesNotQualify_IsRefused`;
  - `Contractor_WithAGrantNotListingTheAction_IsRefusedThatAction`;
  - the `WriteAccess_Contractor*` cases.
- **UI rollback and message:**
  - `RestAssetProviderConfirmedWritesTests`: `ARefusedUpdate_*`, `ARefusedAdd_WithdrawsTheFeature`,
    `ARefusedDelete_*`, `WriteRejected_IsRaisedOncePerFailure_…_AfterTheRollback`,
    `AnAddOrUpdate_TheSilosEditAccessDoesntCover_IsNotSent`;
  - `HybridLodMapLayerRendererSiloTests`: a rejection releases the overlay and shows the tile copy again.
  - `MapWorkspace` shows `map.writeRejected[Reason]` (`.map-write-rejected`).

### §3 Unauthorized callers

- **`SiloFeatureWritesEndpointTests`:**
  - `Member_WithoutEdit_IsRefusedCreateAndUpdate`;
  - `Member_WithEditButNotDelete_IsRefusedDelete`;
  - `CallerWithoutAnOrganization_IsRefusedEveryWrite`;
  - `TokenAndMembershipDisagree_IsRefusedAsOrganizationMismatch`;
  - `ForeignUser_WithEditAtHomeButNoGrant_IsRefusedEveryWrite`;
  - `ForeignUser_WithAGrantFromAnotherOrganization_IsRefused`;
  - `WriteAccess_ForeignUserWithoutAGrant_IsNothing`;
  - `WriteAccess_CallerWithoutAnOrganization_IsNothing`;
  - `WriteAccess_Anonymous_IsRefused`.
- **`OrganizationMismatchEndpointTests`** and **`CallerOrganizationTests`** (XD01-492): a token organization that
  differs from the identity record's is `403 organization.mismatch`, on WMS too, and resolves to no organization.
- **The UI stays read-only:**
  - `FeatureEditingTests` (`A_silo_without_write_access_is_read_only`,
    `A_silo_edits_and_deletes_as_far_as_its_write_access_grants`);
  - `AssetFormReadOnlyTests`: Save hidden, inputs disabled, a submit writes nothing;
  - `MapContextMenuTests`: Save/Delete hidden without access;
  - `RestAssetProviderSiloWriteAccessTests` (`NoAccess_IsTheReadOnlySiloCapabilities`,
    `ASiloWithoutAnyAccess_SendsNoConfirmedWrite`).

### §4 Isolation and non-regression

- `A_silo_write_moves_only_the_owning_organizations_tile_version` and the live run above.
- `NoSiloTenancyFeatureWritesTests`: the kernel without `SiloOrganizationId` keeps the shared `Guid.Empty` behaviour.
- `TheKernelsEntry_ConfirmsEachWrite_WithoutTheHeader_AndWithoutAskingForWriteAccess`.
- `TheKernelsEntry_NeverAsks_AndKeepsItsCapabilities`.
- `FeatureEditingTests.The_kernels_REST_entry_may_edit_and_delete_whatever_its_write_access_says`.

## Known gaps (not in XD01-491's scope)

- **A contractor can write but not see.** A silo's tiles and reads serve the caller's own organization plus the
  shared rows. A contractor with an `OrganizationGrant` can therefore write COELBA features through the API, but does
  not see COELBA's features on the map to select them. Grant-aware tile and read scopes are **XD01-497**, now
  implemented: the grant decides the contractor's tiles, `GET features/{id}` and `features/bounds` too
  (`deploy/distributor-silo/README.md`, *What a contractor sees*).
- **A feature id over 36 characters answers `500`.** The cause is the `varchar(36)` key; it should answer `400`.
  This predates the epic.
- **Leaflet mode was not exercised live.** The `deploy/web` container runs MapLibre, and silos are drawn from tiles
  in MapLibre only (XD01-489). The Leaflet write path is the same provider, covered by §1's tests.
