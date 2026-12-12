using GeoAssets.FieldService.Contractors;
using GeoAssets.Shared.Services.FieldWork;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Shared.Components.FieldWork;

/// <summary>
/// XD01-645: adds a US catalog item or a newer version of one (from its effective date, closing the version in effect), or —
/// given <see cref="Editing"/> — corrects one version's text and factors in place. Checked with <see cref="UsCatalogRules"/>
/// before it's sent; the server's refusals (a version not after every earlier one, a value out of range) stay in the form.
/// </summary>
public sealed partial class UsCatalogEntryForm
{
    [Inject] private IServiceProvider ServiceProvider { get; set; } = null!;
    [Inject] private ILogger<UsCatalogEntryForm> Logger { get; set; } = null!;
    [Inject] private TimeProvider TimeProvider { get; set; } = null!;

    /// <summary>The version to correct; null adds a new one.</summary>
    [Parameter] public UsCatalogEntry? Editing { get; set; }

    /// <summary>Prefills a new version of this item code (its text and factors from <see cref="Editing"/>'s shape).</summary>
    [Parameter] public UsCatalogEntry? NewVersionOf { get; set; }

    [Parameter] public EventCallback<UsCatalogEntry> OnSaved { get; set; }
    [Parameter] public EventCallback OnCancel { get; set; }

    private string _itemCode = string.Empty;
    private string _unit = string.Empty;
    private string _description = string.Empty;
    private decimal _baseUsFactor;
    private decimal _regionalMultiplier = 1m;
    private decimal _rate;
    private DateTime _effectiveFrom;
    private bool _saving;
    private string? _error;

    protected override void OnInitialized()
    {
        var source = Editing ?? NewVersionOf;
        _effectiveFrom = TimeProvider.GetUtcNow().UtcDateTime.Date;
        if (source is null) return;

        _itemCode = source.ItemCode;
        _unit = source.Unit;
        _description = source.Description;
        _baseUsFactor = source.BaseUsFactor;
        _regionalMultiplier = source.RegionalMultiplier;
        _rate = source.MonetaryConversionRate;
        if (Editing is not null)
            _effectiveFrom = Editing.EffectiveFrom;
    }

    private async Task SaveAsync()
    {
        var client = ServiceProvider.GetService<IUsCatalogClient>();
        if (client is null) return;

        var edit = new UsCatalogEntryEdit(_description, _unit, _baseUsFactor, _regionalMultiplier, _rate);
        var request = new UsCatalogEntryRequest(
            _itemCode, _description, _unit, _baseUsFactor, _regionalMultiplier, _rate, DateTime.SpecifyKind(_effectiveFrom.Date, DateTimeKind.Utc));
        _error = Editing is null ? UsCatalogRules.Refusal(request) : UsCatalogRules.Refusal(edit);
        if (_error is not null) return;

        _saving = true;
        try
        {
            var outcome = Editing is null ? await client.AddAsync(request) : await client.EditAsync(Editing.Id, edit);
            switch (outcome.Result)
            {
                case UsCatalogWriteResult.Saved when outcome.Entry is not null:
                    await OnSaved.InvokeAsync(outcome.Entry);
                    return;
                case UsCatalogWriteResult.VersionOverlap:
                    _error = L["usCatalog.versionOverlap"];
                    break;
                case UsCatalogWriteResult.NotFound:
                    _error = L["usCatalog.notFound"];
                    break;
                default:
                    _error = outcome.Message ?? L["usCatalog.refused"];
                    break;
            }
        }
        catch (HttpRequestException ex)
        {
            Logger.LogWarning(ex, "The US catalog write failed");
            _error = L["usCatalog.failed"];
        }
        finally
        {
            _saving = false;
        }
    }
}
