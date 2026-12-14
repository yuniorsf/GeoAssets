using GeoAssets.IpBilling.Calculation;
using GeoAssets.IpBilling.FaturamentoLedger;
using GeoAssets.IpBilling.Fiscalizacao;
using GeoAssets.IpBilling.GrantSync;
using GeoAssets.IpBilling.Levantamento;
using GeoAssets.IpBilling.Oficio;
using GeoAssets.IpBilling.Recalculation;
using GeoAssets.IpBilling.Repositories;
using GeoAssets.IpBilling.Resolution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GeoAssets.IpBilling.Persistence;

/// <summary>DI registration helpers for the GeoAssets IP-billing (GEOS_FAT_IP) persistence layer.</summary>
public static class IpBillingEFCoreServiceExtensions
{
    /// <summary>
    /// Registers <see cref="IpBillingDbContext"/> and the EF Core implementations of every
    /// IP-billing reference-data repository.
    ///
    /// <paramref name="configureDb"/> should set the database provider, e.g.:
    /// <code>
    ///   services.AddIpBillingPersistence(o => o.UseNpgsql(connectionString,
    ///       npgsql => npgsql.MigrationsAssembly("GeoAssets.IpBilling.Server")));
    /// </code>
    /// </summary>
    public static IServiceCollection AddIpBillingPersistence(
        this IServiceCollection services,
        Action<DbContextOptionsBuilder> configureDb)
    {
        services.AddDbContext<IpBillingDbContext>(configureDb);

        services.AddScoped<ILampTypeRepository, EFLampTypeRepository>();
        services.AddScoped<IMunicipioRepository, EFMunicipioRepository>();

        // The município grant-sync outbox (XD01-395): one scoped instance on the same context as the município repository,
        // so a save commits the município and its queued grant change together.
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<EFMunicipioGrantSyncOutbox>();
        services.AddScoped<IMunicipioGrantSyncQueue>(sp => sp.GetRequiredService<EFMunicipioGrantSyncOutbox>());
        services.AddScoped<IMunicipioGrantSyncStore>(sp => sp.GetRequiredService<EFMunicipioGrantSyncOutbox>());
        services.AddScoped<IUnidadeOrganizacionalRepository, EFUnidadeOrganizacionalRepository>();
        services.AddScoped<IIpTransformerIndexRepository, EFIpTransformerIndexRepository>();
        services.AddScoped<IFaturamentoRepository, EFFaturamentoRepository>();
        services.AddScoped<IFaturamentoLedgerService, FaturamentoLedgerService>();
        services.AddScoped<IFaturamentoManualEntryService, FaturamentoManualEntryService>();
        services.AddScoped<ITransformerResolver, DbTransformerResolver>();
        services.AddScoped<ILevantamentoRepository, EFLevantamentoRepository>();

        // NullInterveningOperationLookup covers a different concern (Levantamento's
        // cross-time transformer-history lookup) than Ofício's own data below — see that
        // type's own doc comment for why "no coverage" is still correct there.
        services.AddScoped<IInterveningOperationLookup, NullInterveningOperationLookup>();
        services.AddScoped<ILevantamentoCalculationService, LevantamentoCalculationService>();

        services.AddScoped<IDistribuidoraRepository, EFDistribuidoraRepository>();
        services.AddScoped<IDistribuidoraReader>(sp => sp.GetRequiredService<IDistribuidoraRepository>());
        services.AddScoped<IDistribuidoraLampWattageRepository, EFDistribuidoraLampWattageRepository>();
        services.AddScoped<IDistribuidoraLampWattageReader>(
            sp => sp.GetRequiredService<IDistribuidoraLampWattageRepository>());
        // XD01-320: inspection postings store their retroactive window; a Distribuidora's postings
        // are recalculated with its lamp chart (preview, then apply under its row lock).
        services.AddScoped<EFInspectionRecalculationStore>();
        services.AddScoped<IInspectionRecalculationStore>(sp => sp.GetRequiredService<EFInspectionRecalculationStore>());
        services.AddScoped<IInspectionPostingWindowWriter>(sp => sp.GetRequiredService<EFInspectionRecalculationStore>());
        services.AddScoped<IInspectionLedgerPoster, InspectionLedgerPoster>();

        services.AddScoped<IFiscalizacaoRepository, EFFiscalizacaoRepository>();
        services.AddScoped<IFiscalizacaoCalculationService, FiscalizacaoCalculationService>();

        services.AddScoped<IOficioRepository, EFOficioRepository>();
        services.AddScoped<IOficioCalculationService, OficioCalculationService>();

        services.AddScoped<IInspectionChartSources, InspectionChartSources>();
        services.AddScoped<IInspectionLineSource, InspectionLineSource>();
        services.AddScoped<IInspectionRecalculationService, InspectionRecalculationService>();

        return services;
    }
}
