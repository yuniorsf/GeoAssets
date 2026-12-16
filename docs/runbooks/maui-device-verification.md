# Runbook: verifying the MAUI app on devices (XD01-461)

The MAUI work of ADR-002 (XD01-423, 438, 463, 464, 465, 460) and XD01-476 was unit-tested and built, but never run on
a device. This runbook is the one checklist for that run: setup, the steps with their exact expected results, and a
results table per platform to fill in and paste on XD01-461. MapLibre mode has its own checklist, **XD01-460 A–G**
(the resolution comment on [XD01-460](https://xdicor.atlassian.net/browse/XD01-460)); run it after this one, on the
same builds, and record it there.

## What was verified without a device (2026-11-27, Mac, Xcode 27.2, .NET 10 MAUI workloads 10.0.20)

| Check | Result |
|---|---|
| `dotnet build apps/GeoAssets.MAUI -f net10.0-android` | 0 warnings, 0 errors; produces `com.geoassets.app-Signed.apk` (`libe_sqlcipher.so` for arm64-v8a and x86_64; `MainActivity` is the launcher in the merged manifest) |
| `dotnet build apps/GeoAssets.MAUI -f net10.0-ios` | 0 warnings, 0 errors; produces `iossimulator-arm64/GeoAssets.MAUI.app` (not run: this Mac has no simulator runtime) |
| `dotnet build apps/GeoAssets.MAUI -f net10.0-maccatalyst` | 0 warnings, 0 errors; produces `maccatalyst-arm64/GeoAssets.app` (ad-hoc signed) |
| Mac Catalyst launch | The process starts, adopts the UIScene life cycle and stays up (40 s observed, no managed exception in its console or unified log). Its window could not be seen: the session had no WindowServer access (`screencapture`: *could not create image from display*), so no UI was driven or looked at. |
| SQLCipher on the Mac Catalyst runtime (temporary probe in the launched app, not shipped) | develop's order: provider `e_sqlite3`, no `cipher_version`, file header `SQLite format 3` (plaintext). This PR's order: provider `e_sqlcipher`, `cipher_version` 4.5.2 community, header random; a plaintext file encrypted in place, its row read back with the key. |
| SecureStorage on Mac Catalyst, ad-hoc signed | `Error adding record: MissingEntitlement`: the offline database can't get its key. With a `keychain-access-groups` entitlement the ad-hoc app is killed at launch (exit 137). A provisioning profile for `com.geoassets.app` is needed (see Setup). |
| `tests/GeoAssets.MAUI.Tests` | the SQLCipher provider, the plaintext-to-encrypted upgrade, and the pre-XD01-438 tile table migrated on an existing database with data (`SqlCipherDatabaseTests`) |

Found and fixed by XD01-461 (so every step below starts from this PR or later):

- **The app could not be installed anywhere.** `GeoAssets.MAUI` built a library: no `OutputType=Exe`, no Android
  `MainApplication`/`MainActivity`, no iOS/Mac Catalyst `Main`. It now builds an `.apk`/`.app` (Windows stays a library).
- **iOS/Mac Catalyst apps built with the 27 SDKs don't launch without the UIScene life cycle** (*"UIScene life cycle is
  required for apps built with this SDK"*, observed). Both now declare a scene manifest and `SceneDelegate`; the iOS
  sign-in callback is also taken from the scene (`SceneOpenUrl`).
- **The SQLCipher database was written in plaintext.** sqlite-net-pcl 1.11 replaced the SQLCipher provider with plain
  SQLite, which ignores the key. `SqlCipherDatabase` now selects SQLCipher after it, encrypts a plaintext file in place
  on first open, and refuses a connection that isn't SQLCipher's.
- `App`'s constructor was `internal`, which MAUI's container can't call (it would have failed at start-up).

## Setup (every platform)

1. **Build from develop at or after the XD01-461 merge.** No earlier commit produces an installable app, so there is no
   older install in the field: the *upgrade* steps below use an install of this build and a hand-made old database.
2. **`apps/GeoAssets.MAUI/appsettings.Local.json`**: copy `appsettings.Local.json.example`. The file is git-ignored and
   embedded over `appsettings.json` when it exists (XD01-403), so real ids stay out of the public repository. Rebuild
   after editing it.
   - `GeoAssetsServer:BaseUrl` and `ServiceOrders:ApiBaseUrl`: an **https** gateway the device can reach (`localhost` is
     the device itself; Android blocks cleartext and iOS ATS blocks `http`).
   - `AzureAdCiamMaui:Authority`/`ClientId`: real values (the map page needs a signed-in user), never committed. The
     registration needs the redirect URI `msauth.com.geoassets.app://auth`, the one the app uses on every mobile platform
     (XD01-573); the platform files already declare its scheme, so nothing else changes per environment.
   - For step 8 only: `OfflinePacks:LargePackWarningMegabytes` = `1` (any pack over 1 MB then counts as large).
3. **Signing.**
   - Android: the debug keystore is created automatically.
   - **iOS device**: build with a signing identity and a provisioning profile for `com.geoassets.app` only:
     `dotnet build apps/GeoAssets.MAUI -f net10.0-ios -p:RuntimeIdentifier=ios-arm64 -p:CodesignKey="Apple Development: …"
     -p:CodesignProvision="<the profile's name or UUID>"`. Since XD01-596 the project signs such a build with its own
     `Platforms/iOS/Entitlements.Signed.plist`: the keychain access groups `$(AppIdentifierPrefix)com.geoassets.app`
     (SecureStorage, which holds the offline database's key; the first group is the default one) and
     `$(AppIdentifierPrefix)com.microsoft.adalcache` (MSAL's token cache), the team prefix filled in from the profile.
     No entitlements file of your own is needed. The profile must allow those groups (a team profile's
     `<team>.*` does). Without a profile a device build stops with *Could not find any available provisioning profiles*
     (observed).
   - **iOS simulator**: the default build (no profile) carries no entitlements, as before. The iOS 27 simulator can't
     complete an MSAL sign-in whatever the entitlements (XD01-403, observed: it ignores the app's keychain groups), so
     sign-in and SecureStorage are checked on a device. To build it with keychain groups anyway, pass your own literal
     ones: an `Entitlements.plist` whose `keychain-access-groups` are `<any 10 characters>.com.geoassets.app` and
     `<the same>.com.microsoft.adalcache`, built with `-p:CodesignEntitlements=<file> -p:CodesignKey=-` (an explicit
     `CodesignEntitlements` always wins over the project's).
   - **Mac Catalyst**: a build given `-p:CodesignProvision=<a Mac Catalyst profile for com.geoassets.app>` (and its
     `CodesignKey`) gets `Platforms/MacCatalyst/Entitlements.Signed.plist`, the same groups. The default ad-hoc build
     carries none: it launches but can't use SecureStorage (`MissingEntitlement`, observed), and with a keychain
     entitlement an ad-hoc app is killed at launch (exit 137, observed), so steps 4–9 need the signed build.
4. **Packs** on a computer, then on the device (Android: `adb push <file> /sdcard/Download/`; iOS simulator: drag the
   file onto the simulator → Files; iOS device: Files/AirDrop; Mac: any folder):
   - a **vector** pack with polygons and lines crossing tile seams, e.g. from the network import CLI:
     `plan --export pmtiles --min-zoom 10 --max-zoom 14`;
   - a **raster** pack (PNG, JPEG or WebP tiles);
   - for step 8, any pack over the threshold from setup 2.
5. **Logs.** Android: `adb logcat | grep -i -E "geoassets|dotnet|mono|sqlite|chromium"`. iOS simulator:
   `xcrun simctl launch --console booted com.geoassets.app`. Mac Catalyst: run
   `…/GeoAssets.app/Contents/MacOS/GeoAssets.MAUI` from a terminal, or `log stream --predicate 'process == "GeoAssets.MAUI"'`.
   Debug builds enable the Web inspector (Safari → Develop; Chrome `chrome://inspect`).
6. **Where the app keeps its data** (`FileSystem.AppDataDirectory`; the database is `geoassets-offline.db3`, the packs
   `offline-packs/<id>.pmtiles` with `offline-packs/pack-info/<id>.json`):
   - Android: `/data/data/com.geoassets.app/files/` — `adb exec-out run-as com.geoassets.app ls -la files files/offline-packs`;
   - iOS simulator: `"$(xcrun simctl get_app_container booted com.geoassets.app data)/Library/"`;
   - iOS device: the app container's `Library/` (Xcode → Devices → Download Container);
   - Mac Catalyst: `~/Library/` (observed — the app isn't sandboxed, so its files sit in the user's Library root).
7. **Is the database encrypted?** The first 16 bytes must **not** be `SQLite format 3`:
   Android `adb exec-out run-as com.geoassets.app head -c 16 files/geoassets-offline.db3 | xxd`; elsewhere
   `head -c 16 <data dir>/geoassets-offline.db3 | xxd`. The file appears the first time an offline store is used (a
   vector pack drawing is the first in these steps), not at launch.

## Steps (every platform)

| # | Step | Expected result |
|---|---|---|
| 1 | Fresh install (uninstall first), launch. | The app opens on the sign-in page (`MauiLogin`); no crash, no unhandled exception in the log. iOS/Mac Catalyst: no *UIScene life cycle is required* message. Verified on the iOS Simulator (iPhone 18 Pro, iOS 27.2) on 2026-12-03 by XD01-571, the first build whose `.razor` files are compiled. Since XD01-573 it also opens with the shipped placeholders (or any invalid `AzureAdCiamMaui` value): pressing *Ingresar con Microsoft* then shows *El inicio de sesión no está configurado…* naming the setting. |
| 2 | Sign in. | The CIAM sign-in opens with no *AADSTS50011* (redirect URI mismatch); after signing in the browser returns to the app (iOS: through the scene, `msauth.com.geoassets.app://auth`) and the map page opens. Back on the sign-in page with no error is XD01-581 (fixed): the signed-in state wasn't authenticated. |
| 3 | **Map page (XD01-476).** Look at the page. | `Index` under `MainLayout`: sidebar with its nav (*Offline maps* after Collections), top bar, the Leaflet map with OpenStreetMap; panels open and close. Shared panels and the field-work pages show their text in the device's language — Spanish, English or Portuguese, Spanish otherwise (XD01-647; before it they showed their localization keys). |
| 4 | **Path-only pick + import (XD01-423/438).** Collections → connect → *Offline map pack (PMTiles)* → pick the vector pack. | The picker lists `.pmtiles` files (Android: `application/vnd.pmtiles`/`octet-stream`; Apple: `public.data`). It connects; the map fits to the pack and draws its points, lines and polygons. `offline-packs/<16 hex>.pmtiles` has the pack's exact size and `pack-info/<id>.json` its file name; no `.partial` left. Memory doesn't grow by the pack's size. Database: encrypted (setup 7). Note in *Notes*: Android's picker copies a content URI into `cache/` first (`adb exec-out run-as com.geoassets.app du -sh cache`) — record that size. |
| 5 | **Offline draw.** Airplane mode on, kill the app, cold-start it, connect the same pack again (MAUI keeps no pool across starts). | Starts with the cached sign-in; the pack connects without a second copy (`offline-packs` unchanged) and draws with no network. Pan and zoom: tiles keep drawing. |
| 6 | **Seams (XD01-463).** Zoom to a polygon and a line that cross tile boundaries. | One outline per polygon, no line along a tile edge; one line, no gap or overlap at the seam; panning doesn't redraw them as pieces. |
| 7 | **Raster pack (XD01-465).** Connect the raster pack, online and then in airplane mode. | Drawn as a basemap: over OpenStreetMap inside its bounds, under every feature and the vector pack; the map fits to its bounds; past its highest zoom it scales up, below its lowest nothing. Works offline. |
| 8 | **Large pack (XD01-465).** With the threshold from setup 2, connect a pack over it, then press Connect again. | First Connect: the dialog says the pack is large, its size, that importing copies it and to keep the app open; nothing new in `offline-packs`. Second Connect: imported and drawn. Connecting it once more later doesn't ask again. |
| 9 | **Offline maps panel (XD01-464).** Open *Offline maps*. Delete a pack another (not active) collection draws, then try the active collection's. | Each pack: name, kind (map features / basemap), size, date added, zooms, area, the collections drawing it; the total. Delete asks for confirmation, takes the pack off the map, removes `<id>.pmtiles` and `pack-info/<id>.json`, and the total drops. The active collection's pack can't be deleted (disabled, with a hint). |
| 10 | **Binary pick (Bytes).** | Not reachable in MAUI today: its plugins are Rest and PMTiles, and the only `Bytes` file field is the Shapefile plugin's, which MAUI doesn't compose. Record *N/A* unless that changes. |
| 11 | **Upgrade, real.** Keep the data from steps 4–9, install a newer build over it (Android `adb install -r`; iOS `simctl install`/Xcode over the app; Mac Catalyst rebuild in place), launch, sign in, connect a stored pack. | No data loss: `offline-packs` and the database are still there, the database still encrypted and opening (the pack draws), no new key prompt. |
| 12 | **Upgrade, old database.** App not running. Replace the database with a plaintext pre-XD01-438 one (below), launch, sign in, draw a vector pack. | The database is encrypted in place (setup 7; no `geoassets-offline.db3.encrypting` left), the tile table gains `ContentType`/`ContentEncoding` and accepts the pack's tiles (the pack draws). The old row can't be read back without the key on a device; `SqlCipherDatabaseTests` asserts it is kept. |
| 13 | **MapLibre mode.** Run XD01-460's checklist A–G on this build. | As listed there; record on XD01-460. |

The old database for step 12 (`CachedAtUtc` is in .NET ticks):

```bash
sqlite3 geoassets-offline.db3 '
CREATE TABLE "local_vector_tiles"("Key" varchar primary key not null, "Z" integer, "X" integer, "Y" integer, "Data" blob, "CachedAtUtc" bigint);
INSERT INTO local_vector_tiles VALUES ('"'"'5:10:12'"'"', 5, 10, 12, x'"'"'01020304'"'"', 639264402000000000);'
head -c 16 geoassets-offline.db3 | xxd   # SQLite format 3 — plaintext, as before XD01-461
```

Put it in place — Android: `adb push geoassets-offline.db3 /data/local/tmp/` then
`adb shell run-as com.geoassets.app cp /data/local/tmp/geoassets-offline.db3 files/`; iOS simulator / Mac Catalyst:
copy it into the data directory from setup 6.

## Per platform

**Android** (device or emulator, API 23+; an emulator needs a system image — none is installed on the dev Mac):
`dotnet build apps/GeoAssets.MAUI -f net10.0-android -c Debug`, then
`adb install -r apps/GeoAssets.MAUI/bin/Debug/net10.0-android/com.geoassets.app-Signed.apk` and
`adb shell monkey -p com.geoassets.app 1` (or `dotnet build … -t:Run`). `adb` is at
`~/Library/Android/sdk/platform-tools/adb`. Extra: in step 4 also pick from a cloud provider (Drive) to get a real
content URI; in step 5 also turn the device off and on.

**iOS** (device, or a simulator after `xcodebuild -downloadPlatform iOS`): simulator —
`dotnet build apps/GeoAssets.MAUI -f net10.0-ios -c Debug <signing from setup 3>`, then
`xcrun simctl install booted apps/GeoAssets.MAUI/bin/Debug/net10.0-ios/iossimulator-arm64/GeoAssets.MAUI.app` and
`xcrun simctl launch --console booted com.geoassets.app`; device — add `-p:RuntimeIdentifier=ios-arm64` and run with
`-t:Run`. Extra: in step 4 pick from iCloud Drive and from *On My iPhone* (a security-scoped URL; the picker hands the
app a temporary copy, which the import copies into `offline-packs`); in step 5 also restart the device.

**Mac Catalyst**: `dotnet build apps/GeoAssets.MAUI -f net10.0-maccatalyst -c Debug <signing from setup 3>`, then
`open apps/GeoAssets.MAUI/bin/Debug/net10.0-maccatalyst/maccatalyst-arm64/GeoAssets.app`. An ad-hoc build is enough for
steps 1–3; steps 4–12 need the signed build. Extra: use the mouse and the trackpad (right-click on a feature opens its
menu in Leaflet mode). After editing an `Info.plist`, build with `--no-incremental` (an incremental build kept the old
one, observed).

**Windows**: not shipped — the Windows TFM builds only on Windows and stays a library (no `Platforms/Windows` entry
point). Record *N/A*.

The .NET for iOS/Mac Catalyst workload on the dev Mac (26.4) predates its Xcode (27.2), so `GeoAssets.MAUI.csproj`
sets `ValidateXcodeVersion=false`; with the matching Xcode, pass `-p:ValidateXcodeVersion=true` to have it checked.

## Results

Fill one block per platform and run, then paste it on XD01-461.

| Platform | OS version | Device or simulator | Build (commit) | Pass/Fail | Notes |
|---|---|---|---|---|---|
| Android | | | | | |
| iOS | | | | | |
| Mac Catalyst | | | | | |
| Windows | — | — | — | N/A | not shipped |

Per step (copy for each platform):

| # | Step | Pass/Fail | Notes (what was seen; log lines; sizes) |
|---|---|---|---|
| 1 | Fresh install, launch | | |
| 2 | Sign in | | |
| 3 | Map page (XD01-476) | | |
| 4 | Path-only pick + import | | |
| 5 | Offline draw | | |
| 6 | Seams (XD01-463) | | |
| 7 | Raster pack (XD01-465) | | |
| 8 | Large pack (XD01-465) | | |
| 9 | Offline maps panel (XD01-464) | | |
| 10 | Binary pick (Bytes) | N/A | not reachable in MAUI's composition |
| 11 | Upgrade, real | | |
| 12 | Upgrade, old database | | |
| 13 | MapLibre A–G (XD01-460) | | recorded on XD01-460 |

A failure is fixed on XD01-461 or split out as its own Error ticket linked to it.

## Unattended runs on the emulator (XD01-656)

The steps below and XD01-643's checklist need a signed-in app. Against the real CIAM tenant only a person can sign in;
against the isolated E2E stack (`deploy/test/README.md`) the agent or anyone can, with the stack's test personas:

```bash
scripts/maui-device-e2e.sh emulator                   # geoassets-api34 (Android 14, google_apis, root) with GPS and the camera image
scripts/maui-device-e2e.sh                            # stack, CA, adb reverse, seed, E2E APK, camera first run, sign-in
scripts/maui-device-e2e.sh --skip-apk --skip-seed     # after an emulator reboot: CA and reverse again
```

What a person would do at the emulator (XD01-662):

```bash
scripts/maui-device-e2e.sh gps -15.7943 -47.8826 --seconds 90 &   # GNSS fixes while the app asks for the location
scripts/maui-device-e2e.sh camera-qr 'YT-000123'                  # the next photo is of this QR code
scripts/maui-device-e2e.sh camera-image evidence.jpg              # … or of this image
scripts/maui-device-e2e.sh camera-shoot                           # once the app opened the camera: shutter, then keep it
scripts/maui-device-e2e.sh offline on                             # airplane mode, no adb reverse, open connections closed; `offline off` undoes it
```

- **What the app talks to**: the stack's gateway (`http://localhost:18090`) and identity provider
  (`https://localhost:18085`), both through `adb reverse`. Nothing of the developer stack (`deploy/server`) or the real
  tenant is used, and `appsettings.Local.json` is not read over by anything: the E2E profile is embedded only by a build
  with `-p:GeoAssetsSettingsProfile=E2E`, last. A build without it is the app as shipped — rebuild without the property
  before testing against the real tenant again.
- **Signed in as** `field-service-contractor` (FieldService contractor, `FieldTechnician`), or `--persona <username>`.
  Its *Field work* list holds two dispatched CEMAR orders and one FTTH order (see the seed in `deploy/test/README.md`).
- **The emulator's trust store** is changed only in memory (tmpfs + bind mounts): a reboot restores it. The script then
  re-adds the CA (it checks the zygote's store first).
- **Offline steps**: airplane mode alone does not cut the app off — `adb reverse` tunnels `localhost` over the adb
  link — so `offline on` also removes the tunnels and `offline off` restores them. Removing a tunnel keeps the
  connections it already carries, and the app's HTTP client reuses its pooled one, so an action right after would
  still be sent: `offline on` closes the device's connections to 18085/18090 (`ss -K`, as root) and fails if any is
  left (XD01-672). The script grants the app location
  and camera up front, so no system prompt stops a run.
- **GNSS**: an AVD made with `hw.gps=no` acknowledges `adb emu geo fix` and drops it (`dumpsys location`: gps
  `last location=null`); `emulator` sets `hw.gps=yes`. The fix comes through the emulator's GNSS hardware, so the app's
  `IsFromMockProvider` checks (photo evidence, the pole census interlock) accept it — unlike a test provider
  (`cmd location providers add-test-provider`), which they rightly refuse. The system hears fixes only while an app asks
  for the location: start `gps` in the background before the step that asks, for longer than the app's wait.
- **Camera**: `emulator` starts the AVD with `-camera-back imagefile:~/.cache/geoassets/device-e2e/camera.png`, which
  the emulator re-reads whenever a camera app opens, so `camera-image`/`camera-qr` set the *next* photo. The 960 × 1280
  portrait still keeps only the left 9/16 of a 4:3 image (scaled to cover the frame): `camera-qr` frames its code
  there; frame an image of your own the same way. The system camera's first-run screen and its location prompt are
  passed by `prepare` (location denied for good).
- **What it can't prove**: anything about the real tenant — consent, its sign-in pages, its token audiences (XD01-593,
  XD01-597). Those stay on the real tenant with a person signing in.

## Field work on Android (XD01-618)

The contractor flow of XD01-218 on a real Android device, against the local Compose stack with FieldService.Server.
Run it after steps 1–3 above pass on the same build. What it found still missing is epic XD01-636.

### Setup

1. **Stack.** The `deploy/server` stack with the gateway on host port 8090 and FieldService.Server behind it
   (`/api/field-service/**`): its `fieldservice-server` service, whose database the `fieldservice-server-migrate` service
   migrates on every `up` (XD01-638). Set `FIELDSERVICE_SERVICE_AUTH_*` in `deploy/server/.env` for its kernel calls
   (`deploy/server/README.md` "Field service").
2. **`appsettings.Local.json`** (setup 2 above): `GeoAssetsServer:BaseUrl` and `FieldServiceServer:BaseUrl` =
   `http://localhost:8090`, `ServiceOrders:ApiBaseUrl` = `http://localhost:8090/api/workflow`. Plain `http` works only
   on the device's loopback (`Platforms/Android/Resources/xml/network_security_config.xml`); reach the Mac's gateway
   through it with `adb reverse tcp:8090 tcp:8090` (again after every reconnect of the cable).
3. **Build and install a standalone APK.** A Debug build uses fast deployment (assemblies outside the APK), which an
   `adb install` alone can't run:
   ```bash
   dotnet build apps/GeoAssets.MAUI -f net10.0-android -p:EmbedAssembliesIntoApk=true
   adb install -r apps/GeoAssets.MAUI/bin/Debug/net10.0-android/com.geoassets.app-Signed.apk
   adb shell am start -n com.geoassets.app/crc649909e16684c468d7.MainActivity
   ```
4. **Driving the WebView from the Mac.** There is no navigation to the field-work pages yet, so open them by URL
   through the WebView's DevTools socket (Debug builds):
   ```bash
   adb forward tcp:9333 localabstract:webview_devtools_remote_$(adb shell pidof com.geoassets.app)
   curl -s http://localhost:9333/json   # the page's webSocketDebuggerUrl
   ```
   then `Runtime.evaluate` `Blazor.navigateTo('/field-work/execution')` (or `/field-work/pole-census/<poleId>`) over that socket,
   or open `chrome://inspect` in Chrome. The forward names the app's pid: redo it after every restart of the app.
5. **Network off and on.** Airplane mode from the Mac, so the device stays on the cable:
   `adb shell cmd connectivity airplane-mode enable|disable`. The app syncs only on a transition into connectivity
   (`ConnectivitySyncTrigger`) — there is no sync at start-up and no sync button — so turning it off and on again is
   what triggers a sync.
6. **Data to look at.** Orders: `geoassets_field_service."ServiceOrders"` (`Status`, `AttributesJson`, `RowVersion`);
   postings: the `field_service` schema; the pole: `geoassets.geo_entity.custom_attributes`. Never record a device
   location in the results: the device's fixes stay on the device.

Known on the device: the Android Back key acts as the browser's back and leaves the page (a census form being filled
is lost); the app draws under the system bars; shared panels show localization keys.

### Steps

| # | Step | Expected result |
|---|---|---|
| F1 | Install, sign in (setup 3). | The map page opens signed in. |
| F2 | Dispatch a `field-work` order to the technician's organization (by API — no dispatch UI yet), open `/field-work/execution` on the device. | The order (synced into the device's store) shows with its status. |
| F3 | Work the order: arrive, start, complete (online — the execution page has no offline mode, photos or measurements yet). | Each transition is saved; the server's `RowVersion` advances; no 409 on the next transition (XD01-622). |
| F4 | Offline census: airplane mode on, open `/field-work/pole-census/<poleId>` within 15 m of the pole with a fix of 10 m or better, submit; airplane mode off; repeat the off/on. | The submission queues (*queued for sync*), syncs once on reconnect: one census order, the pole's occupants written once; the second off/on sends nothing new. |
| F5 | Inspect the completed order (`POST /api/field-service/orders/<id>/inspect` with the order's current `RowVersion`), then again. | The first posts the order's US lines against the client's catalog and ends it `Inspected`; the repeat is refused (XD01-625) and posts nothing. |

### Results — 2026-12-08 to 2026-12-10

| Device | Android | Build | Stack |
|---|---|---|---|
| Samsung Galaxy Tab A7 Lite (SM-T220), arm64, GNSS MediaTek MT6631 | 14 | develop after XD01-621 + the XD01-622/625/626 fixes, Debug, `EmbedAssembliesIntoApk=true` | local Compose + FieldService.Server container |

| # | Pass/Fail | Notes |
|---|---|---|
| F1 | Pass | After XD01-621 (the app crashed at launch before it). |
| F2 | Pass | Order dispatched by API; no dispatch/assignment API or UI for a contractor technician; a technician of the contractor's own organization gets 404 on the distributor's order (XD01-641). The page renders outside the layout and calls the order *another organization's* (MAUI's current user has no organization, XD01-639); no navigation to the page (XD01-642). |
| F3 | Pass after XD01-622 | The second transition answered 409 until the server returned the saved `RowVersion`. No checklist for plain field work; `CompletedAt` stays empty; nothing written to the order's action log (XD01-640). |
| F4 | Blocked | The census needs a fix of 10 m or better (`GpsAccuracyGate`) within 15 m of the pole (`PoleCensusProximityGate`); this tablet's GNSS gave no fix at all in several outdoor tries, and its network location (13–20 m online, 100 m in airplane mode) is refused — the gate is right. The pole lookup itself needed XD01-626 (the kernel answered 401 without the user's token). Replayed from the Web instead: the same census pushed twice to `POST /api/field-service/sync/service-orders` with one idempotency key gave one order and one occupancy write, but the second push was applied as an update (`duplicate: false`) — a census's first push doesn't stamp its idempotency key (XD01-637). |
| F5 | Pass after XD01-625 | First inspection: 200, 2 postings. A repeat with a stale `RowVersion`: 409. A repeat with the current one posted again until XD01-625. No inspect or catalog UI (XD01-645). |

### Results — 2026-12-13 (emulator, unattended)

The run that closes XD01-618. The device's GNSS works here, so F4 is no longer blocked. Each step was driven by
`scripts/maui-device-e2e.sh` (setup above) and the WebView's DevTools, and checked in the stack's databases. Offline
steps are airplane mode, with the tunnels removed and, since XD01-672, the app's open connections closed.

| Device | Android | Build | Stack |
|---|---|---|---|
| Android Emulator, AVD `geoassets-api34` (`pixel_tablet`, arm64, google_apis, `hw.gps=yes`) | 14 | develop `5265168c`, then with XD01-670/671, Debug, E2E profile, `EmbedAssembliesIntoApk=true` | isolated E2E Compose stack (`geoassets-test`) |

| # | Pass/Fail | Notes |
|---|---|---|
| F1 | Pass | Installed and signed in as `field-service-contractor` with no human step (XD01-656). |
| F2 | Pass | The seeded CEMAR orders dispatched to the contractor (E2E-DEVICE-0001/0002, another organization's under its grant) are listed under *Field work* and open on the execution page. |
| F3 | Pass | Worked offline: Accept & Depart, Confirm Arrival (GNSS at the pole), Start Work, Complete were each saved on the device. On reconnect one sync sent them in order: the server shows `Scheduled → Dispatched → EnRoute → OnSite → InProgress → Completed`, `CompletedAt` set, no 409. A measurement recorded offline reached the server the same way. A second off/on sent nothing: the order's `RowVersion` and the action log were unchanged, and only the sync's two reads went out. The page kept saying "it will be sent when you are back online" after the background sync had sent it (XD01-671, fixed). |
| F4 | Pass after XD01-670 | Offline, a long press on `e2e-kernel-pole-001` on the map opens *Pole census* from the map's copy of the pole (XD01-668). The GNSS interlock passed and the census was queued. On reconnect it synced as one census order. The pole's write-back was first refused: the kernel answered 404 to a batch addressed to the contractor's organization for a shared pole, and the push failed with 500 (XD01-670). After the fix, the census wrote the pole's `occupants`, `structuralCondition`, `clearanceMeasurements` and `band500mmCompliant` into the shared catalog. A second off/on sent nothing new. |
| F5 | Pass after XD01-669 | `cemar-operator` (Supervisor) got 403 until XD01-669 seeded `serviceorders:approve`; then the US catalog item was created (201). The completed order's BoQ lines were set in the database, because nothing writes them yet (XD01-673). Inspection answered 200: 1 posting, 3 US, R$ 37.50, order `Inspected`, its outbox message dispatched to the kernel. Repeating with the stale `RowVersion`, and again with the current one, answered 400 (`Inspected → Inspected`) and posted nothing. |

## Map tool bar and feature framing (XD01-690)

The checks of XD01-690 for the map tool bar (XD01-687) and feature framing (XD01-688), numbered as on that ticket.
They ran on emulators through `scripts/maui-device-e2e.sh` (setup above), with taps and key events sent by `adb` and
the layout read through the WebView's DevTools.

- **Phone width**: a second AVD, created once with `avdmanager create avd -n geoassets-phone-api34 -k
  "system-images;android-34;google_apis;arm64-v8a" -d pixel_7` and started by `scripts/maui-device-e2e.sh emulator
  --avd geoassets-phone-api34`. Run one emulator at a time. On a new AVD, Chrome's first-run notifications prompt
  covers the sign-in form: dismiss it once (*No thanks*) and run `prepare` again.
- **MapLibre build**: put `{"MapInterop":{"RenderMode":"MapLibre"}}` in `apps/GeoAssets.MAUI/appsettings.Local.json`
  (git-ignored, embedded before the E2E profile), build with `prepare`, then delete the file. Without it the app draws
  with Leaflet.
- **Reduced motion**: set Android's three animation scales to 0 (`adb shell settings put global
  window_animation_scale 0`, and `transition_animation_scale`, `animator_duration_scale`), then restart the app: the
  WebView reads `prefers-reduced-motion` only at start.
- **A user without `features:edit`**: `prepare --persona cemar-viewer --skip-seed --skip-apk` after signing out.

### Results — 2026-12-15 (emulators)

| Device | Screen (CSS px) | Android | Build | Stack |
|---|---|---|---|---|
| Android Emulator, AVD `geoassets-api34` (`pixel_tablet`, arm64, google_apis) | 1280 × 716 landscape, 800 × 1196 portrait, dpr 2 | 14 | develop `a8eedd0c` + XD01-692/693 (PR #410), Debug, E2E profile; Leaflet, then MapLibre | isolated E2E Compose stack (`geoassets-test`), persona `kernel-admin` |
| Android Emulator, AVD `geoassets-phone-api34` (`pixel_7`, arm64, google_apis) | 412 × 839, dpr 2.625 | 14 | the same; MapLibre, then Leaflet | the same |
| iPhone | — | — | — | Blocked: needs a physical iPhone (the simulator can't sign in) and the team profile renewed (expired 2026-12-11) |

| # | Check | Tablet, Leaflet | Tablet, MapLibre | Phone, Leaflet | Phone, MapLibre | Notes |
|---|---|---|---|---|---|---|
| 1 | Phone width | N/A | N/A | Fail (XD01-694); Pass after it | Fail (XD01-694); Pass after it | Icon-only segments, one row, clear of the zoom control and attribution; context strip and selection chip on rows of their own. The Select and Draw sheets open off the top of the screen, over the bar (XD01-694). |
| 2 | Properties panel on a phone | — | — | Pass | Pass | Bottom sheet 504 of 839 px (60 %). The bar stays usable; the selection notice sits under the bar, above the sheet, readable (checked in MapLibre; the same markup in Leaflet). |
| 3 | Tablet, portrait and landscape | Fail (XD01-695); Pass after it | Fail (XD01-695); Pass after it | — | — | Landscape: one row, no overlap. Portrait without the panel: the 460 px map shows the bar icon-only, no overlap. Portrait with the panel open: the dock shrinks to 84 px and the bar spills over the zoom control, under the sidebar and under the panel. |
| 4 | Light and dark themes | Pass | Pass | — | — | Dark: bar text `#cdd6f4` on `#1e1e2e`, active segment dark on `#89b4fa`. |
| 5 | Touch targets | Pass | Pass | Pass | Pass | Every bar target and Draw menu item is at least 44 px. The map's own zoom buttons are smaller (Leaflet 34 px, MapLibre 29 px). The Draw menu raises the soft keyboard on open (XD01-696). |
| 6 | Drawing by taps | Pass | Pass | Pass | Pass | A typed point, a line (finished by tapping its last vertex again) and an untyped polygon each open the form, and the bar returns to Navigate. A Navigate tap afterwards opens no form (XD01-692's fix, on the device). *Área* is disabled in the menu by design (no fixed shape: drawn from *Without type*). |
| 7 | Select by taps | Pass | Pass | Pass | Pass | Click selection by taps. Box and Fence gestures complete, but MAUI answers *Selecting by area isn't available in this app yet* by design (`UnavailableMapSelectionResolver`, XD01-310). |
| 8 | Read-only entries | Fail (XD01-697, XD01-698) | Fail (XD01-697) | — | — | Silo without write access and offline pack: Draw disabled with the right reason, but only as a tooltip (XD01-697). A user without `features:edit` (`cemar-viewer`): Draw stays enabled and the write is refused on Save (XD01-698). In MapLibre only the silo was checked; the decision doesn't depend on the render mode. |
| 9 | Remembered choices | Pass | Pass | — | — | After a force-stop and restart, S armed the last selection tool and D drew the last choice. Keys per user and tenant in `com.geoassets.app_preferences.xml`: `geoassets.mapTools.<user>.kernel`, `….cemar.local`, and a separate key for `cemar-viewer`. |
| 10 | Long press (MapLibre) | N/A | Pass | N/A | — | The context menu opens on a pole with Navigate and with Select (Click) armed, with no text selected. With Box or Fence armed no menu opens, by design (`bindLongPress` drops a press while selecting an area). |
| 11 | Hardware keyboard | Pass | Pass | N/A | N/A | Key events from `adb`: N, S (cycles Click, Box, Fence), D (last choice) and Esc switch tools. Keys typed in a text field stay in the field. Esc with a menu open closes only the menu and focuses its ▾. With the soft keyboard up, the first Esc closes the keyboard. |
| 12 | Framing above the bottom sheet | — | — | Pass | Pass | A pole tapped under the sheet is framed at y 228, the middle of the strip between the bar (bottom 120) and the sheet (top 336); tapped again there, the map doesn't move. |
| 13 | When the map moves | Pass | Pass | Pass | Pass | A comfortably visible pole doesn't move the map; a pole under the panel pans; from zoom 14 a pole goes to 17; at 18 it stays at 18. Small area → 18. Long line and large area zoom out: tablet Leaflet 11 (ratio 0.46 and 0.23), tablet MapLibre 11.1 and 11.9 (0.50, 0.42), phone Leaflet 10 (0.35, 0.17), phone MapLibre 10.5 (0.50, 0.25). Leaflet's whole zooms land below 50 %. |
| 14 | Fast taps | Pass | — | — | — | Only the last tapped pole is framed (one `moveend`). Leaflet's touch tap emulation zooms in one level on two taps within about 250 ms, wherever they land. |
| 15 | Reduced motion | Pass | Pass | — | — | Animations on: the re-zoom animates (Leaflet 253 ms; MapLibre 24 frames, 401 ms) and the pan takes 16 frames. Scales 0 and a restart: `prefers-reduced-motion` matches and both moves take one frame. |

*—*: not run on that device; the behaviour doesn't depend on the screen size, and it passed on the other device.

Observations not filed as tickets:

- MAUI offers Box and Fence although it can't select by area (check 7).
- The area-selection notice stays after a tool change and catches taps just under the bar until it is closed.
- Leaflet zooms in on two quick taps on different features (check 14).

Phone width, MapLibre and Leaflet (check 1):

![Tool bar at phone width, MapLibre](images/xd01-690-phone-tool-bar-maplibre.png)
![Tool bar at phone width, Leaflet](images/xd01-690-phone-tool-bar-leaflet.png)

The Select menu at phone width (XD01-694), and the tablet in portrait with the panel open (XD01-695):

![Select menu off the top of the screen](images/xd01-690-phone-select-menu.png)
![Tool bar spilling over the zoom control and under the panel](images/xd01-690-tablet-portrait-panel.png)

### Re-run of checks 1 and 3 — 2026-12-16 (emulators)

The same emulators, stack and persona as above, with the build of PR #412 (XD01-694 and XD01-695: commit `3d31e94b` on
develop `a8eedd0c`), Leaflet and MapLibre. Both checks pass.

| # | Check | Tablet, Leaflet | Tablet, MapLibre | Phone, Leaflet | Phone, MapLibre | Notes |
|---|---|---|---|---|---|---|
| 1 | Phone width | N/A | N/A | Pass | Pass | Select: a full-width sheet along the screen's bottom (y 690–839), its three items on screen, the segments (y 67–115) uncovered. A tap on the map beside it closes it and opens nothing. Draw: the sheet ends above the soft keyboard (y 158–527, search field visible; the keyboard still comes up on open, XD01-696); with the keyboard closed it spans y 252–839 and scrolls to its last item. The bar: one row, icon-only, every target at least 44 px, clear of the zoom control and attribution. |
| 3 | Tablet, portrait and landscape | Pass | Pass | — | — | Portrait (800 × 1196) with a pole selected: the panel is a bottom sheet across the map (y 565–1196); the bar is one row of five targets (x 396–744), clear of the zoom control, the sidebar and the panel; the pole is framed at y 342, midway between the bar (bottom 120) and the sheet. Landscape (1280 × 716): the panel stays at the side (300 px) and the bar sits beside it, nothing overlapping. |

While a menu is open its backdrop also dims the bar, and a tap on the bar closes the menu, as on the desktop.

![Select sheet at phone width after XD01-694](images/xd01-690-phone-select-sheet-fixed.png)
![Tablet in portrait with the panel as a bottom sheet after XD01-695](images/xd01-690-tablet-portrait-panel-fixed.png)
