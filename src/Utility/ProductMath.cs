namespace Utility;

public static class ProductMath
{
    public static decimal ToBaseQuantity(decimal quantity, decimal factor) =>
        Round(quantity * factor);

    public static decimal FromBaseQuantity(decimal quantity, decimal factor) =>
        factor <= 0 ? throw new ArgumentOutOfRangeException(nameof(factor)) : Round(quantity / factor);

    public static decimal ConvertUnitPrice(decimal price, decimal sourceFactor, decimal targetFactor) =>
        sourceFactor <= 0 || targetFactor <= 0
            ? throw new ArgumentOutOfRangeException(nameof(sourceFactor))
            : Round(price * targetFactor / sourceFactor);

    public static decimal ConvertCurrency(decimal value, Currency from, Currency to, decimal usdToIqd)
    {
        if (from == to) return Round(value);
        if (usdToIqd <= 0) throw new ArgumentOutOfRangeException(nameof(usdToIqd));
        return Round(from == Currency.IQD ? value / usdToIqd : value * usdToIqd);
    }

    public static decimal SalePriceForMargin(decimal cost, decimal marginPercent) =>
        Round(cost * (1 + marginPercent / 100));

    public static decimal? MarginPercent(decimal cost, decimal salePrice) =>
        cost <= 0 ? null : Round((salePrice - cost) / cost * 100);

    private static decimal Round(decimal value) => decimal.Round(value, 4, MidpointRounding.AwayFromZero);
}
