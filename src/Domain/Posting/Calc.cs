namespace Domain.Posting;

/// <summary>Pure calculation rules (docs/01, docs/05 §1). No database; unit tested.</summary>
public static class Calc
{
    public const int Scale = 4;

    public static decimal R(decimal v) => Math.Round(v, Scale, MidpointRounding.AwayFromZero);

    /// <summary>Line value before the header discount: quantity × (price − discount per unit).
    /// Analysis p.14: 4 × 1,600 with a 100 discount per unit = 6,000.</summary>
    public static decimal LineGross(decimal quantity, decimal price, decimal unitDiscount) => R(quantity * (price - unitDiscount));

    /// <summary>Value issued at the average: the whole value when the whole quantity leaves.</summary>
    public static decimal ValueOut(decimal onHand, decimal value, decimal qty) =>
        qty >= onHand ? value : R(value * qty / onHand);

    /// <summary>
    /// Spreads the header discount over the lines in proportion to their value; the rounding remainder
    /// goes to the last line with a non-zero value, so Σ net = Σ gross − header discount exactly.
    /// </summary>
    public static decimal[] DistributeHeaderDiscount(IReadOnlyList<decimal> gross, decimal headerDiscount)
    {
        var net = gross.ToArray();
        var total = gross.Sum();
        if (headerDiscount == 0 || total == 0) return net;
        var last = -1;
        for (var i = 0; i < net.Length; i++) if (gross[i] != 0) last = i;
        decimal given = 0;
        for (var i = 0; i < net.Length; i++)
        {
            if (i == last) continue;
            var share = R(headerDiscount * gross[i] / total);
            net[i] = gross[i] - share;
            given += share;
        }
        if (last >= 0) net[last] = gross[last] - (headerDiscount - given);
        return net;
    }

    /// <summary>
    /// Removing a quantity at a specific value (returns to supplier, reversals). Returns the value left on hand
    /// and the variance to write off: leftover value when nothing remains, or the shortfall if value went negative.
    /// </summary>
    public static (decimal Value, decimal Variance) ValueAfterSpecificOut(decimal onHand, decimal value, decimal qty, decimal outValue)
    {
        var remainingQty = onHand - qty;
        var remaining = value - outValue;
        if (remainingQty == 0 && remaining != 0) return (0, remaining);
        if (remaining < 0) return (0, remaining);
        return (remaining, 0);
    }

    /// <summary>Installment schedule (docs/01 §3): rounded to 250 IQD, remainder on the last due;
    /// a due day missing in a month falls on that month's last day.</summary>
    public static List<(int Seq, DateOnly Due, decimal Amount)> Schedule(decimal total, int count, DateOnly firstDue, decimal roundTo = 250)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        var each = roundTo > 0 ? Math.Round(total / count / roundTo, MidpointRounding.AwayFromZero) * roundTo : R(total / count);
        // Rounding up must never leave the last due empty or negative, nor make the others zero: round down then,
        // and do not round at all when a due is smaller than the rounding step.
        if (roundTo > 0 && (each <= 0 || total - each * (count - 1) <= 0)) each = Math.Floor(total / count / roundTo) * roundTo;
        if (each <= 0) each = R(total / count);
        var list = new List<(int, DateOnly, decimal)>();
        for (var i = 0; i < count; i++)
        {
            var month = new DateOnly(firstDue.Year, firstDue.Month, 1).AddMonths(i);
            var day = Math.Min(firstDue.Day, DateTime.DaysInMonth(month.Year, month.Month));
            var amount = i == count - 1 ? total - each * (count - 1) : each;
            list.Add((i + 1, new DateOnly(month.Year, month.Month, day), amount));
        }
        return list;
    }

    /// <summary>Rounding step of installment dues: 250 for dinars (docs/01 §3), whole units for dollars.</summary>
    public static decimal InstallmentStep(Utility.Currency currency) => currency == Utility.Currency.IQD ? 250 : 1;

    /// <summary>Oldest-first allocation of an amount over remaining balances; returns the share of each.</summary>
    public static decimal[] OldestFirst(IReadOnlyList<decimal> remaining, decimal amount)
    {
        var shares = new decimal[remaining.Count];
        for (var i = 0; i < remaining.Count && amount > 0; i++)
        {
            var take = Math.Min(remaining[i], amount);
            if (take <= 0) continue;
            shares[i] = take;
            amount -= take;
        }
        return shares;
    }
}
