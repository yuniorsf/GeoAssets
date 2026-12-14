namespace GeoAssets.FieldService.Server;

/// <summary>
/// XD01-677: every endpoint this host maps, in the order <c>Program.cs</c> mapped them before — the crew, ledger and
/// evidence routes, then the ERP integrations and archetype modules, then the ISP module; a module only when its
/// <c>Modules:{Name}:Enabled</c> toggle (default <see langword="true"/>) is on. Called by <c>Program.cs</c> after its
/// middleware.
/// </summary>
internal static class FieldServiceRoutes
{
    public static WebApplication MapFieldServiceApis(this WebApplication app)
    {
        MapCoreRoutes(app);
        MapIntegrationAndArchetypeRoutes(app);
        MapIspRoutes(app);
        return app;
    }

    private static void MapCoreRoutes(WebApplication app)
    {
        // AllowAnonymous: API documentation discoverability shouldn't itself require a bearer token —
        // deliberate, minor exception to "every endpoint requires an authenticated caller by default".
        app.MapOpenApi().AllowAnonymous();

        // Contractor US ledger REST endpoints under /api/field-service/contractor-us-ledger (XD01-207) —
        // see ContractorUsLedgerRestApiExtensions for the full endpoint list.
        app.MapContractorUsLedgerApi();

        // SAP WeBUY clearing-package export under /api/field-service/erp/sap-webuy (XD01-255) — see
        // SapWeBuyClearingPackageRestApiExtensions.
        app.MapSapWeBuyClearingPackageApi();

        // Mobile offline-sync endpoints under /api/field-service/sync (XD01-208) — see
        // FieldServiceSyncRestApiExtensions for the full endpoint list.
        app.MapFieldServiceSyncApi();

        // Supervisor sign-off endpoint under /api/field-service/orders (XD01-248) — see
        // FieldWorkInspectionRestApiExtensions for the full endpoint list.
        app.MapFieldWorkInspectionApi();
        // XD01-645: the organization's US catalog the inspection posts against, listed and edited from the Web.
        app.MapUsCatalogApi();

        // Crew-facing guarded field-work transition endpoint under /api/field-service/orders (XD01-295)
        // — see FieldWorkTransitionRestApiExtensions for the full endpoint list.
        app.MapFieldWorkTransitionApi();

        // XD01-652: a field-work order's evidence photos (upload) and the key the device signs them with.
        app.MapFieldWorkPhotoApi();
        // XD01-674: the order organization's US catalog codes its crew records BoQ lines with (no units or rates).
        app.MapFieldWorkCatalogItemCodesApi();

        // XD01-641: the distributor dispatches a field-work order to a contractor's technician under the contractor's mirrored
        // grant; the technician then reaches that order through the sync and transition routes above.
        app.MapFieldWorkContractorDispatchApi();
        app.MapFieldWorkOrderListApi();

        // Contractor governance portal endpoints under /api/field-service/contractor-governance-portal
        // (XD01-238) — see ContractorGovernancePortalRestApiExtensions for the full endpoint list.
        app.MapContractorGovernancePortalApi();

        // Evidence HMAC re-verification endpoint under /api/field-service/evidence (XD01-278) — see
        // EvidenceVerificationRestApiExtensions for the full endpoint list.
        app.MapEvidenceVerificationApi();

        // SCADA/OMS breaker-trip ingest under /api/field-service/topology/traverse (XD01-239) — see
        // ScadaTopologyTraverseRestApiExtensions.
        app.MapScadaTopologyTraverseApi();
    }

    private static void MapIntegrationAndArchetypeRoutes(WebApplication app)
    {
        // SAP PM/S4HANA inbound work-order webhook + outbound BAPI confirmation under
        // /api/field-service/sap-pm (XD01-231) — see SapPmModuleRestApiExtensions for the full endpoint
        // list. Same independently-toggled module shape as Electrical/Sanitation/NeutralPole below.
        if (app.Configuration.GetValue("Modules:SapPm:Enabled", defaultValue: true))
            app.MapSapPmApi();

        // Totvs Protheus nightly-sync trigger under /api/field-service/erp/totvs/sync (XD01-253) — see
        // TotvsProtheusSyncApiExtensions for the full endpoint list.
        if (app.Configuration.GetValue("Modules:Totvs:Enabled", defaultValue: true))
            app.MapTotvsProtheusSyncApi();

        // Sienge nightly-sync trigger under /api/field-service/erp/sienge/sync (XD01-254) — see
        // SiengeSyncApiExtensions for the full endpoint list.
        if (app.Configuration.GetValue("Modules:Sienge:Enabled", defaultValue: true))
            app.MapSiengeSyncApi();

        // Day-to-day dynamic dispatch advisory preview under /api/field-service/dispatch/advisory-plan
        // (XD01-256) — see DynamicDispatchAdvisoryRestApiExtensions.
        app.MapDynamicDispatchAdvisoryApi();

        // Archetype domain modules (XD01-212) — independently toggled, independently mapped. A module
        // left disabled (or one whose own registration fails) never prevents another from mapping: each
        // MapXModuleApi() call only ever adds its own routes, so there's nothing shared to break.
        if (app.Configuration.GetValue("Modules:Electrical:Enabled", defaultValue: true))
            app.MapElectricalModuleApi();

        if (app.Configuration.GetValue("Modules:Sanitation:Enabled", defaultValue: true))
            app.MapSanitationModuleApi();

        if (app.Configuration.GetValue("Modules:NeutralPole:Enabled", defaultValue: true))
            app.MapNeutralPoleModuleApi();
    }

    private static void MapIspRoutes(WebApplication app)
    {
        // ISP vertical host scaffolding (XD01-279) — webhook ingestion shell + IGeoCoreClient proxy that
        // XD01-280/281/283/284 register their real logic behind. Same independently-toggled module shape
        // as Electrical/Sanitation/NeutralPole above.
        if (app.Configuration.GetValue("Modules:Isp:Enabled", defaultValue: true))
        {
            app.MapIspModuleApi();

            // CTO splitter port capacity tracking & occupancy heatmap (XD01-281) — same module toggle,
            // registered right alongside the scaffolding it builds on.
            app.MapIspCtoOccupancyApi();

            // OTDR .SOR trace ingestion & emergency fault dispatch (XD01-283).
            app.MapIspOtdrFaultDispatchApi();

            // Concessionaire compliance dossier exporter (XD01-284).
            app.MapIspComplianceDossierApi();

            // Pole-sharing audit & yellow-tag legal defense evidence repository (XD01-285).
            app.MapIspPoleAuditApi();

            // Emergency legal defense dossier generator (XD01-286).
            app.MapIspLegalDefenseDossierApi();

            // FTTH drop-install order transitions (XD01-280) — the BSS/OSS activation-webhook trigger.
            app.MapFtthDropInstallApi();

            // Lease-invoice settlement run trigger + paid-webhook reconciliation (XD01-268).
            app.MapLeaseInvoiceSettlementApi();
        }
    }
}
