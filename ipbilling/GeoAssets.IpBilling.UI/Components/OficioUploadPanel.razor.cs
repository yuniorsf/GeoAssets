using GeoAssets.IpBilling.Oficio;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace GeoAssets.IpBilling.UI.Components;

/// <summary>
/// Unlike <c>FiscalizacaoUploadPanel</c>, this also carries a <c>NumeroPrefeitura</c> field
/// (document-level metadata, not a spreadsheet column — see <c>OficioWorkbookRow</c>'s doc
/// comment, XD01-186) and handles the duplicate-número conflict path (XD01-185): on a 409, the
/// uploaded <see cref="IBrowserFile"/> reference is kept so "Supersede and retry" can re-open
/// its stream and resubmit without asking the user to re-pick the file.
/// </summary>
public partial class OficioUploadPanel
{
    [Parameter, EditorRequired] public string OrderId { get; set; } = string.Empty;
    [Parameter] public EventCallback OnUploaded { get; set; }

    private string _numeroPrefeitura = string.Empty;
    private bool _uploading;
    private int? _successCount;
    private string? _genericError;
    private List<OficioUploadRowError> _rowErrors = [];
    private OficioDuplicateNumeroRejectedException? _duplicateConflict;
    private IBrowserFile? _pendingFile;

    /// <summary>The duplicate-número alert's key: município, número and the holding order's title (XD01-686).</summary>
    public const string DuplicateNumeroKey = "ipBilling.oficio.duplicateNumero";

    /// <summary>What the holding order is called when the server didn't name it.</summary>
    public const string AnotherOrderKey = "ipBilling.oficio.anotherOrder";

    /// <summary>The conflict's município name, else <c>common.unknownMunicipio</c> — never its id.</summary>
    private string ConflictMunicipio(OficioDuplicateNumeroRejectedException conflict) =>
        IsName(conflict.MunicipioName) ? conflict.MunicipioName!.Trim() : L["common.unknownMunicipio"];

    /// <summary>The holding order's title, else <see cref="AnotherOrderKey"/> — its id is the badge beside the text.</summary>
    private string ConflictOrderTitle(OficioDuplicateNumeroRejectedException conflict) =>
        IsName(conflict.ExistingOrderTitle) ? conflict.ExistingOrderTitle!.Trim() : L[AnotherOrderKey];

    private static bool IsName(string? text) => !string.IsNullOrWhiteSpace(text) && !Guid.TryParse(text, out _);

    private async Task OnFileSelectedAsync(InputFileChangeEventArgs e)
    {
        _pendingFile = e.File;
        await UploadAsync(e.File);
    }

    private async Task HandleSupersedeAsync()
    {
        if (_duplicateConflict is null || _pendingFile is null) return;

        _uploading = true;
        StateHasChanged();

        try
        {
            await Client.SupersedeAsync(_duplicateConflict.ExistingServiceOrderId, performedBy: null);
            _duplicateConflict = null;
            await UploadAsync(_pendingFile);
        }
        catch (Exception ex)
        {
            _genericError = IpBillingErrorText.ForException(ex, L);
            _uploading = false;
            StateHasChanged();
        }
    }

    private async Task UploadAsync(IBrowserFile file)
    {
        _uploading = true;
        _successCount = null;
        _genericError = null;
        _rowErrors = [];
        _duplicateConflict = null;
        StateHasChanged();

        try
        {
            using var stream = file.OpenReadStream(maxAllowedSize: 20 * 1024 * 1024);
            var numeroPrefeitura = string.IsNullOrWhiteSpace(_numeroPrefeitura) ? null : _numeroPrefeitura;
            var count = await Client.UploadAsync(OrderId, numeroPrefeitura, stream, file.Name);
            _successCount = count;
            _pendingFile = null;
            await OnUploaded.InvokeAsync();
        }
        catch (OficioDuplicateNumeroRejectedException ex)
        {
            _duplicateConflict = ex;
        }
        catch (OficioUploadRejectedException ex)
        {
            _rowErrors = [.. ex.RowErrors];
            _genericError = IpBillingErrorText.ForException(ex, L);
        }
        catch (Exception ex)
        {
            _genericError = IpBillingErrorText.ForException(ex, L);
        }
        finally
        {
            _uploading = false;
            StateHasChanged();
        }
    }
}
