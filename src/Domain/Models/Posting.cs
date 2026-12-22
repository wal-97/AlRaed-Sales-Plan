using Utility;

namespace Domain.Models;

public enum DocumentStatus { Draft = 1, Posted = 2, Reversed = 3 }

/// <summary>
/// Any business document: invoices, returns, quotations, stock documents and vouchers.
/// A draft can be edited or deleted; a posted document is never edited, only reversed by a linked document.
/// </summary>
public class Document
{
    public int Id { get; set; }
    public DocumentType Type { get; set; }
    public DocumentStatus Status { get; set; } = DocumentStatus.Draft;
    /// <summary>Assigned from the sequence when posted; null for drafts.</summary>
    public long? Number { get; set; }
    public DateOnly Date { get; set; }
    public int? AccountId { get; set; }
    public Account? Account { get; set; }
    public string? CustomerName { get; set; }
    public string? CustomerPhone { get; set; }
    /// <summary>The customer's address as typed on the sale side (a walk-in customer has no card to hold it).</summary>
    public string? CustomerAddress { get; set; }
    public int? WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public int? TargetWarehouseId { get; set; }
    public Warehouse? TargetWarehouse { get; set; }
    public int? CashBoxId { get; set; }
    public Account? CashBox { get; set; }
    public Currency Currency { get; set; } = Currency.IQD;
    /// <summary>IQD per USD, stored at posting; 1 for IQD documents.</summary>
    public decimal ExchangeRate { get; set; } = 1;
    public PriceLevel? PriceLevel { get; set; }
    public decimal HeaderDiscount { get; set; }
    /// <summary>Amount paid in cash on the invoice itself (to/from <see cref="CashBoxId"/>).</summary>
    public decimal Paid { get; set; }
    /// <summary>Voucher amount; for account opening: signed (+ debit / − credit).</summary>
    public decimal Amount { get; set; }
    /// <summary>Account transfer only: the account that receives (debited); <see cref="AccountId"/> gives (credited).</summary>
    public int? TargetAccountId { get; set; }
    public Account? TargetAccount { get; set; }
    /// <summary>Account transfer only: dollars moved alongside <see cref="Amount"/> (dinars); 0 elsewhere.</summary>
    public decimal UsdAmount { get; set; }
    public string? Notes { get; set; }
    public string? Reason { get; set; }
    public int? SourceDocumentId { get; set; }
    public int? ReversalOfId { get; set; }
    public string? IdempotencyKey { get; set; }
    public DateTime? PostedAt { get; set; }
    public int? PostedBy { get; set; }
    public int? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public List<DocumentLine> Lines { get; set; } = [];
    public List<PaymentApplication> Applications { get; set; } = [];

    public decimal LinesNet => Lines.Sum(l => l.NetAmount);
}

public class DocumentLine
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public int UnitId { get; set; }
    public ProductUnit? Unit { get; set; }
    /// <summary>Copied from the packaging when the line is written, so later packaging edits do not change it.</summary>
    public decimal Factor { get; set; } = 1;
    /// <summary>In the line's packaging. For stock adjustments: the signed difference.</summary>
    public decimal Quantity { get; set; }
    public decimal BaseQuantity { get; set; }
    public decimal Price { get; set; }
    public decimal LineDiscount { get; set; }
    /// <summary>Line value after its own discount and its share of the header discount (document currency).</summary>
    public decimal NetAmount { get; set; }
    /// <summary>IQD cost per base unit, fixed at posting.</summary>
    public decimal UnitCost { get; set; }
    public int? BatchId { get; set; }
    public StockBatch? Batch { get; set; }
    public string? BatchNo { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    public int? SourceLineId { get; set; }
    /// <summary>Sale return: the item comes back damaged and goes to the damaged warehouse without value.</summary>
    public bool ToDamaged { get; set; }
}

public class StockBatch
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string BatchNo { get; set; } = "";
    public DateOnly? ExpiryDate { get; set; }
}

public class StockBalance
{
    public int ProductId { get; set; }
    public int WarehouseId { get; set; }
    public decimal Quantity { get; set; }
    /// <summary>Total IQD value on hand. The average is derived (Value / Quantity), so the inventory account
    /// always equals Σ Value exactly, with no rounding drift.</summary>
    public decimal Value { get; set; }
    public decimal AverageCost => Quantity == 0 ? 0 : Math.Round(Value / Quantity, 4);
}

public class BatchBalance
{
    public int BatchId { get; set; }
    public int WarehouseId { get; set; }
    public decimal Quantity { get; set; }
}

public class StockMovement
{
    public long Id { get; set; }
    public int DocumentId { get; set; }
    public int? DocumentLineId { get; set; }
    public int ProductId { get; set; }
    public int WarehouseId { get; set; }
    public int? BatchId { get; set; }
    /// <summary>Signed: + in, − out.</summary>
    public decimal BaseQuantity { get; set; }
    /// <summary>Signed IQD value moved; the journal takes exactly this amount.</summary>
    public decimal Value { get; set; }
    public decimal UnitCost { get; set; }
    public long? ReversalOfId { get; set; }
}

public class JournalEntry
{
    public int Id { get; set; }
    public int DocumentId { get; set; }
    public DateOnly Date { get; set; }
    public int? ReversalOfId { get; set; }
    public List<JournalLine> Lines { get; set; } = [];
}

public class JournalLine
{
    public long Id { get; set; }
    public int EntryId { get; set; }
    public int AccountId { get; set; }
    public Currency Currency { get; set; }
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
}

public class AccountBalance
{
    public int AccountId { get; set; }
    public Currency Currency { get; set; }
    /// <summary>Σ debit − Σ credit of the account's journal lines in this currency.</summary>
    public decimal Balance { get; set; }
}

/// <summary>Part of a voucher allocated to an invoice (and optionally to an installment due).</summary>
public class PaymentApplication
{
    public int Id { get; set; }
    public int VoucherId { get; set; }
    public int DocumentId { get; set; }
    public int? PlanDueId { get; set; }
    public decimal Amount { get; set; }
}

public class Plan
{
    public int Id { get; set; }
    public int SaleDocumentId { get; set; }
    public int AccountId { get; set; }
    public string? GuarantorName { get; set; }
    public string? GuarantorPhone { get; set; }
    public string? GuarantorAddress { get; set; }
    public decimal DownPayment { get; set; }
    public int? DownPaymentVoucherId { get; set; }
    public decimal Total { get; set; }
    public int Count { get; set; }
    public DateOnly FirstDueDate { get; set; }
    public bool IsCancelled { get; set; }
    public List<PlanDue> Dues { get; set; } = [];
}

public class PlanDue
{
    public int Id { get; set; }
    public int PlanId { get; set; }
    public int Seq { get; set; }
    public DateOnly DueDate { get; set; }
    public decimal Amount { get; set; }
    public decimal Paid { get; set; }
    public decimal Discounted { get; set; }
    public decimal Remaining => Amount - Paid - Discounted;
}

/// <summary>
/// A cash box counted at the close of a shift: what the books say it holds (dinars and dollars) at that moment, what was
/// counted in it, and who counted. A record only: a difference is not posted to the books.
/// </summary>
public class CashCount
{
    public int Id { get; set; }
    public int CashBoxId { get; set; }
    public Account? CashBox { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    /// <summary>When the count was saved; the next shift of this box starts here.</summary>
    public DateTime CountedAt { get; set; }
    /// <summary>The previous count of this box (null: the box's first count).</summary>
    public DateTime? ShiftStart { get; set; }
    public decimal ExpectedIqd { get; set; }
    public decimal CountedIqd { get; set; }
    public decimal ExpectedUsd { get; set; }
    public decimal CountedUsd { get; set; }
    public string? Notes { get; set; }
}

public class AuditEntry
{
    public long Id { get; set; }
    public int UserId { get; set; }
    public DateTime At { get; set; }
    public string Action { get; set; } = "";
    public int? DocumentId { get; set; }
    public string? Reason { get; set; }
    public string? Before { get; set; }
    public string? After { get; set; }
    /// <summary>For a change to a definition: the kind of record (Product, Account, ...) and its name at the time.</summary>
    public string? Entity { get; set; }
    public string? Record { get; set; }
}
