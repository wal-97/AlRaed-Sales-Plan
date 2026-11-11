using Domain.Models;
using Domain.Posting;
using EntityDB.ContextFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace EntityDB.ServicesFolder.Posting;

/// <summary>Expected business rejection inside a posting transaction (rolled back, reported as a result).</summary>
internal sealed class PostingRejected(ResultCode code, string detail, string? arg = null) : Exception(detail)
{
    public ResultCode Code { get; } = code;
    public string Detail { get; } = detail;
    public string? Arg { get; } = arg;
}

/// <summary>
/// The only writer of StockBalances, BatchBalances and StockMovements (docs/02 principle 1).
/// Balances carry quantity and IQD value; the average is derived, so Σ Value equals the inventory account exactly.
/// Works inside the caller's transaction; rows are locked (UPDLOCK, HOLDLOCK — a missing row's key range is locked
/// too, so the first insert is serialized) in a fixed order before any change. Negative stock is never allowed.
/// </summary>
internal sealed class StockLedger(AppDbContext db)
{
    private readonly Dictionary<(int, int), StockBalance> _rows = [];
    private readonly Dictionary<(int, int), BatchBalance> _batches = [];

    /// <summary>Value written off to stock variance (+ remove from inventory, − add back).</summary>
    public decimal Variance { get; private set; }

    public async Task Lock(IEnumerable<(int Product, int Warehouse)> keys)
    {
        foreach (var (p, w) in keys.Distinct().Where(k => !_rows.ContainsKey(k)).OrderBy(k => k.Product).ThenBy(k => k.Warehouse))
        {
            var row = await db.StockBalances
                .FromSqlInterpolated($"SELECT * FROM StockBalances WITH (UPDLOCK, HOLDLOCK) WHERE ProductId = {p} AND WarehouseId = {w}")
                .SingleOrDefaultAsync();
            if (row is null)
            {
                row = new StockBalance { ProductId = p, WarehouseId = w };
                db.StockBalances.Add(row);
            }
            _rows[(p, w)] = row;
        }
    }

    public async Task LockBatches(IEnumerable<(int Batch, int Warehouse)> keys)
    {
        foreach (var (b, w) in keys.Distinct().Where(k => !_batches.ContainsKey(k)).OrderBy(k => k.Batch).ThenBy(k => k.Warehouse))
        {
            var row = await db.BatchBalances
                .FromSqlInterpolated($"SELECT * FROM BatchBalances WITH (UPDLOCK, HOLDLOCK) WHERE BatchId = {b} AND WarehouseId = {w}")
                .SingleOrDefaultAsync();
            if (row is null) { row = new BatchBalance { BatchId = b, WarehouseId = w }; db.BatchBalances.Add(row); }
            _batches[(b, w)] = row;
        }
    }

    private StockBalance Row(int p, int w) =>
        _rows.TryGetValue((p, w), out var r) ? r : throw new InvalidOperationException($"Stock row {p}/{w} not locked");

    public decimal OnHand(int p, int w) => Row(p, w).Quantity;
    public decimal Average(int p, int w) => Row(p, w).AverageCost;

    /// <summary>Receives a quantity with its IQD value.</summary>
    public void In(Document doc, DocumentLine? line, int p, int w, decimal qty, decimal value, int? batchId, long? reversalOf = null)
    {
        var row = Row(p, w);
        row.Quantity += qty;
        row.Value += value;
        Move(doc, line, p, w, batchId, qty, value, reversalOf);
        Batch(batchId, w, qty);
    }

    /// <summary>Issues at the average; returns the value taken (all of it when the whole quantity leaves).</summary>
    public decimal OutAtAverage(Document doc, DocumentLine? line, int p, int w, decimal qty, int? batchId, string productName)
    {
        var row = Row(p, w);
        Ensure(row, qty, productName);
        var value = Calc.ValueOut(row.Quantity, row.Value, qty);
        row.Quantity -= qty;
        row.Value -= value;
        Move(doc, line, p, w, batchId, -qty, -value, null);
        Batch(batchId, w, -qty);
        return value;
    }

    /// <summary>Issues a quantity at a specific value (returns to supplier, reversals); a leftover or shortfall
    /// of value goes to <see cref="Variance"/>.</summary>
    public void OutAtValue(Document doc, DocumentLine? line, int p, int w, decimal qty, decimal value, int? batchId, string productName,
        long? reversalOf = null)
    {
        var row = Row(p, w);
        Ensure(row, qty, productName);
        var (remaining, variance) = Calc.ValueAfterSpecificOut(row.Quantity, row.Value, qty, value);
        row.Quantity -= qty;
        row.Value = remaining;
        Variance += variance;
        Move(doc, line, p, w, batchId, -qty, -value, reversalOf);
        // The write-off is a value-only movement, so Σ movement values always equals the balance value.
        if (variance != 0) Move(doc, line, p, w, null, 0, -variance, null);
        Batch(batchId, w, -qty);
    }

    private static void Ensure(StockBalance row, decimal qty, string productName)
    {
        if (row.Quantity - qty < 0) throw new PostingRejected(ResultCode.Rejected, "Err_InsufficientStock", productName);
    }

    private void Move(Document doc, DocumentLine? line, int p, int w, int? batch, decimal qty, decimal value, long? reversalOf) =>
        db.StockMovements.Add(new StockMovement
        {
            DocumentId = doc.Id, DocumentLineId = line?.Id, ProductId = p, WarehouseId = w, BatchId = batch,
            BaseQuantity = qty, Value = value, UnitCost = qty == 0 ? 0 : Calc.R(Math.Abs(value / qty)), ReversalOfId = reversalOf,
        });

    private void Batch(int? batchId, int w, decimal qty)
    {
        if (batchId is null) return;
        if (!_batches.TryGetValue((batchId.Value, w), out var b))
            throw new InvalidOperationException($"Batch row {batchId}/{w} not locked");
        if (b.Quantity + qty < 0) throw new PostingRejected(ResultCode.Rejected, "Err_InsufficientBatch");
        b.Quantity += qty;
    }
}

/// <summary>
/// The only writer of JournalEntries, JournalLines and AccountBalances (docs/02 principle 1, docs/03).
/// Entries must balance per currency; account balance rows are locked in a fixed order first.
/// </summary>
internal sealed class GeneralLedger(AppDbContext db)
{
    private readonly Dictionary<(int, Currency), AccountBalance> _rows = [];
    private readonly List<JournalLine> _lines = [];

    public async Task Lock(IEnumerable<(int Account, Currency Currency)> keys)
    {
        foreach (var (a, c) in keys.Distinct().Where(k => !_rows.ContainsKey(k)).OrderBy(k => k.Account).ThenBy(k => k.Currency))
        {
            var row = await db.AccountBalances
                .FromSqlInterpolated($"SELECT * FROM AccountBalances WITH (UPDLOCK, HOLDLOCK) WHERE AccountId = {a} AND Currency = {(int)c}")
                .SingleOrDefaultAsync();
            if (row is null)
            {
                row = new AccountBalance { AccountId = a, Currency = c };
                db.AccountBalances.Add(row);
            }
            _rows[(a, c)] = row;
        }
    }

    public void Debit(int account, Currency c, decimal amount) => Add(account, c, amount, 0);
    public void Credit(int account, Currency c, decimal amount) => Add(account, c, 0, amount);

    private void Add(int account, Currency c, decimal debit, decimal credit)
    {
        // A negative amount flips side, so lines always carry non-negative values on one side.
        if (debit < 0) (debit, credit) = (0, credit - debit);
        if (credit < 0) (debit, credit) = (debit - credit, 0);
        debit = Calc.R(debit);
        credit = Calc.R(credit);
        if (debit == 0 && credit == 0) return;
        _lines.Add(new JournalLine { AccountId = account, Currency = c, Debit = debit, Credit = credit });
    }

    /// <summary>Debit one account and credit another; when their currencies differ the currency position
    /// account bridges them so each currency balances on its own.</summary>
    public void Transfer(int debitAccount, Currency debitCurrency, decimal debitAmount,
        int creditAccount, Currency creditCurrency, decimal creditAmount, int positionAccount)
    {
        Debit(debitAccount, debitCurrency, debitAmount);
        if (debitCurrency == creditCurrency)
        {
            Credit(creditAccount, creditCurrency, creditAmount);
            if (debitAmount != creditAmount) Credit(positionAccount, debitCurrency, debitAmount - creditAmount);
            return;
        }
        Credit(positionAccount, debitCurrency, debitAmount);
        Debit(positionAccount, creditCurrency, creditAmount);
        Credit(creditAccount, creditCurrency, creditAmount);
    }

    /// <summary>Writes the entry and updates balances. Rejects an unbalanced entry.</summary>
    public JournalEntry? Commit(Document doc, int? reversalOf = null)
    {
        if (_lines.Count == 0) return null;
        foreach (var g in _lines.GroupBy(l => l.Currency))
            if (g.Sum(l => l.Debit) != g.Sum(l => l.Credit))
                throw new InvalidOperationException($"Unbalanced entry for document {doc.Id} in {g.Key}");

        var entry = new JournalEntry { DocumentId = doc.Id, Date = doc.Date, ReversalOfId = reversalOf };
        entry.Lines.AddRange(_lines);
        db.JournalEntries.Add(entry);
        foreach (var l in _lines)
        {
            if (!_rows.TryGetValue((l.AccountId, l.Currency), out var row))
                throw new InvalidOperationException($"Account row {l.AccountId}/{l.Currency} not locked");
            row.Balance += l.Debit - l.Credit;
        }
        _lines.Clear();
        return entry;
    }
}
