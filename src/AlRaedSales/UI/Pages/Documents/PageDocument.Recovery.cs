using System.Windows.Threading;
using AlRaedSales.Utils;
using Domain.Models;
using Utility;

namespace AlRaedSales.UI.Pages.Documents;

/// <summary>
/// Unsaved work kept on this machine: a moment after each change the screen is written to a recovery file, removed once
/// it is saved, posted, emptied or discarded. A file left behind (power cut, crash) is offered back at the next sign-in.
/// </summary>
public partial class PageDocument
{
    private readonly Guid _screen = Guid.NewGuid();
    private DispatcherTimer? _recoveryTimer;
    private RecoveredDocument? _pendingRecovery;

    /// <summary>Called whenever the unsaved mark changes: a copy is due, or the copy is no longer needed.</summary>
    private void KeepRecovery()
    {
        if (!_ready) return;
        if (!IsDirty || !Editable || _lines.Count == 0)
        {
            _recoveryTimer?.Stop();
            DraftRecovery.Remove(_screen);
            return;
        }
        if (_recoveryTimer is null)
        {
            _recoveryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _recoveryTimer.Tick += (_, _) =>
            {
                _recoveryTimer.Stop();
                if (IsDirty && Editable && _lines.Count > 0) DraftRecovery.Save(_screen, Snapshot());
            };
        }
        _recoveryTimer.Stop();
        _recoveryTimer.Start();
    }

    /// <summary>The user chose to drop the changes (closing the tab, signing out, closing the program): no copy is kept.</summary>
    public void DiscardRecovery()
    {
        _recoveryTimer?.Stop();
        DraftRecovery.Remove(_screen);
    }

    private RecoveredDocument Snapshot() => new(
        _cashier ? "cashier" : SM.KeyFor(_type), _type, _doc?.Id, DateTime.Now, DpDate.SelectedDate,
        CmbAccount.SelectedValue as int?, IsSaleSide ? CustomerPicker.SearchText : null,
        StoresContact ? TxtCustomerPhone.Text : null, StoresContact ? TxtCustomerAddress.Text : null,
        CmbWarehouse.SelectedValue as int?, CmbTarget.SelectedValue as int?, CmbSource.SelectedValue as int?,
        CmbCurrency.SelectedValue as Currency?, CmbLevel.SelectedValue as PriceLevel?, CmbCashBox.SelectedValue as int?,
        TxtNotes.Text, TxtDiscount.Text, CmbHeaderDiscountKind.SelectedValue is true, TxtPaid.Text,
        _lines.Select(l => new RecoveredLine(l.ProductId, l.UnitId, l.Quantity, l.Price, l.Discount, l.DiscountPercent,
            l.SourceLineId, l.BatchNo, l.Expiry, l.ToDamaged)).ToList());

    /// <summary>
    /// Puts a recovered document back on this screen, unsaved, as it was typed. A recovered edit of a draft opens that
    /// draft first; a draft that was posted or deleted meanwhile is not touched. False when nothing could be put back.
    /// </summary>
    public async Task<bool> Restore(RecoveredDocument r)
    {
        if (!_initialized || !_ready) { _pendingRecovery = r; return true; }
        if (r.DocumentId is int id)
        {
            await Load(id);
            if (_doc?.Id != id || _doc.Status != DocumentStatus.Draft) return false;
        }
        _loading = true;
        if (r.Date is { } date) DpDate.SelectedDate = date;
        CmbAccount.SelectedValue = r.AccountId;
        UpdateContact();
        if (IsSaleSide && r.Customer is not null) CustomerPicker.SetSearchText(r.Customer);
        if (IsReturn) await FillSources();
        CmbSource.SelectedValue = r.SourceDocumentId;
        if (_type == DocumentType.SaleReturn && r.SourceDocumentId is int sourceId) await LoadSaleReturnSource(sourceId);
        if (r.AccountId is int accountId) _accountBalances = await _docs.AccountBalances(accountId);
        CmbWarehouse.SelectedValue = r.WarehouseId;
        CmbTarget.SelectedValue = r.TargetWarehouseId;
        if (r.Currency is { } currency) CmbCurrency.SelectedValue = currency;
        if (r.PriceLevel is { } level) CmbLevel.SelectedValue = level;
        CmbCashBox.SelectedValue = r.CashBoxId;
        _updatingContact = true;
        if (StoresContact)
        {
            TxtCustomerPhone.Text = r.Phone ?? "";
            TxtCustomerAddress.Text = r.Address ?? "";
        }
        _updatingContact = false;
        TxtNotes.Text = r.Notes ?? "";
        CmbHeaderDiscountKind.SelectedValue = r.DiscountPercent;
        TxtDiscount.Text = r.Discount ?? "";
        TxtPaid.Text = r.Paid ?? "";
        _lines.Clear();
        foreach (var l in r.Lines)
        {
            var product = await _products.Get(l.ProductId);
            if (product is null) continue; // deleted meanwhile
            _lines.Add(new LineVm
            {
                ProductId = l.ProductId, ProductName = product.Name,
                WarehouseName = (CmbWarehouse.SelectedItem as Warehouse)?.Name ?? "",
                Units = product.Units.ToList(), UnitId = l.UnitId, TrackBatches = product.TrackBatches, Notes = product.Notes,
                SourceLineId = l.SourceLineId, Quantity = l.Quantity, Price = l.Price, Discount = l.Discount,
                DiscountPercent = l.DiscountPercent, BatchNo = l.BatchNo, Expiry = l.Expiry, ToDamaged = l.ToDamaged,
            });
        }
        _paidTyped = !string.IsNullOrWhiteSpace(r.Paid);
        _loading = false;
        _hasCreatedDocument = true;
        ApplyState();
        _documentDirty = true; // still not saved: the user saves or posts it
        UpdateDirtyMark();
        UpdateTitle();
        UpdateTotals();
        return _lines.Count > 0;
    }

    /// <summary>A recovery handed over before the screen had finished loading.</summary>
    private async Task RestorePending()
    {
        if (_pendingRecovery is not { } r) return;
        _pendingRecovery = null;
        await Restore(r);
    }
}
