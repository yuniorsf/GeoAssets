using System.Globalization;
using GeoAssets.FieldService.Contractors;
using GeoAssets.Shared.Services.FieldWork;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Shared.Pages;

/// <summary>
/// XD01-645: the organization's US catalog — the versioned items a field-work inspection posts its BoQ lines against — read
/// from FieldService one page at a time (<see cref="PageSize"/>, by item code then effective date, filtered by a code
/// prefix), with <see cref="UsCatalogEntryForm"/> to add an item, add a newer version of one in effect, or correct a version.
/// Where the host registers no <see cref="IUsCatalogClient"/> (MAUI), it says the page is unavailable.
/// </summary>
public sealed partial class UsCatalog
{
    public const int PageSize = 50;

    private enum PageState { Loading, Loaded, Failed, Unavailable }

    [Inject] private IServiceProvider ServiceProvider { get; set; } = null!;
    [Inject] private ILogger<UsCatalog> Logger { get; set; } = null!;

    private IUsCatalogClient? _client;
    private PageState _state = PageState.Loading;
    private List<UsCatalogEntry> _entries = [];
    private int _page = 1;
    private int _total;
    private string _filter = string.Empty;
    private string? _appliedFilter;
    private bool _formOpen;
    private int _formKey;
    private UsCatalogEntry? _editing;
    private UsCatalogEntry? _newVersionOf;
    private string? _notice;

    private bool HasNextPage => _page * PageSize < _total;

    private string PageInfo => string.Format(CultureInfo.CurrentCulture, L["usCatalog.pageInfo"], _page, Math.Max(1, (_total + PageSize - 1) / PageSize), _total);

    protected override async Task OnInitializedAsync()
    {
        _client = ServiceProvider.GetService<IUsCatalogClient>();
        if (_client is null)
        {
            _state = PageState.Unavailable;
            return;
        }

        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_client is null) return;

        _state = PageState.Loading;
        try
        {
            var page = await _client.GetPageAsync(_appliedFilter, _page, PageSize);
            _entries = [.. page.Items];
            _total = page.TotalCount;
            _state = PageState.Loaded;
        }
        catch (HttpRequestException ex)
        {
            Logger.LogWarning(ex, "Failed to load the US catalog");
            _state = PageState.Failed;
        }
    }

    private Task SearchAsync()
    {
        _appliedFilter = string.IsNullOrWhiteSpace(_filter) ? null : _filter.Trim();
        _page = 1;
        return LoadAsync();
    }

    private async Task OnFilterKeyAsync(KeyboardEventArgs e)
    {
        if (string.Equals(e.Key, "Enter", StringComparison.Ordinal))
            await SearchAsync();
    }

    private async Task PreviousAsync()
    {
        if (_page <= 1) return;
        _page--;
        await LoadAsync();
    }

    private async Task NextAsync()
    {
        if (!HasNextPage) return;
        _page++;
        await LoadAsync();
    }

    private void StartAdd() => OpenForm(editing: null, newVersionOf: null);

    private void StartEdit(UsCatalogEntry entry) => OpenForm(editing: entry, newVersionOf: null);

    private void StartNewVersion(UsCatalogEntry entry) => OpenForm(editing: null, newVersionOf: entry);

    private void OpenForm(UsCatalogEntry? editing, UsCatalogEntry? newVersionOf)
    {
        _editing = editing;
        _newVersionOf = newVersionOf;
        _notice = null;
        _formKey++;
        _formOpen = true;
    }

    private void CloseForm() => _formOpen = false;

    private Task OnSavedAsync(UsCatalogEntry saved)
    {
        _formOpen = false;
        _notice = string.Format(CultureInfo.CurrentCulture, L["usCatalog.saved"], saved.ItemCode);
        return LoadAsync();
    }

    private static string Number(decimal value) => value.ToString("0.######", CultureInfo.CurrentCulture);

    private string Period(UsCatalogEntry entry) =>
        entry.EffectiveTo is { } end
            ? string.Format(CultureInfo.CurrentCulture, L["usCatalog.periodClosed"], entry.EffectiveFrom.ToString("d", CultureInfo.CurrentCulture), end.ToString("d", CultureInfo.CurrentCulture))
            : string.Format(CultureInfo.CurrentCulture, L["usCatalog.periodOpen"], entry.EffectiveFrom.ToString("d", CultureInfo.CurrentCulture));
}
