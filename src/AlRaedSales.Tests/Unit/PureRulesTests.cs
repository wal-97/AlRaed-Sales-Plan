using EntityDB.ContextFolder;
using Microsoft.EntityFrameworkCore;
using Utility;

namespace AlRaedSales.Tests.Unit;

public class PasswordHasherTests
{
    [Fact]
    public void Verify_accepts_the_right_password_and_rejects_a_wrong_one()
    {
        var (hash, salt, it) = PasswordHasher.Hash("correct horse");
        Assert.Equal(PasswordHasher.DefaultIterations, it);
        Assert.Equal(PasswordHasher.HashSize, hash.Length);
        Assert.True(PasswordHasher.Verify("correct horse", hash, salt, it));
        Assert.False(PasswordHasher.Verify("correct horsE", hash, salt, it));
        Assert.False(PasswordHasher.Verify("correct horse", [], salt, it)); // an empty stored hash never verifies
    }

    [Fact]
    public void Same_password_gets_a_different_salt_and_hash()
    {
        var a = PasswordHasher.Hash("same-password");
        var b = PasswordHasher.Hash("same-password");
        Assert.NotEqual(a.Salt, b.Salt);
        Assert.NotEqual(a.Hash, b.Hash);
    }
}

public class AppCultureTests
{
    [Theory]
    [InlineData("1,234.5", 1234.5)]
    [InlineData("-7.25", -7.25)]
    [InlineData("0.0001", 0.0001)]
    public void Parses_latin_digits_with_dot_decimal(string text, double expected)
    {
        Assert.Equal((decimal)expected, decimal.Parse(text, System.Globalization.NumberStyles.Number, AppCulture.Culture));
    }

    [Fact]
    public void Formats_round_trip_with_latin_digits_and_plain_minus()
    {
        var text = (-1234.5678m).ToString("#,0.####", AppCulture.Culture);
        Assert.Equal("-1,234.5678", text);
        Assert.Equal(-1234.5678m, decimal.Parse(text, System.Globalization.NumberStyles.Number, AppCulture.Culture));
        Assert.Equal("2026/11/11", new DateTime(2026, 11, 11).ToString("d", AppCulture.Culture));
    }

    [Fact]
    public void Money_display_iqd_without_fractions_usd_with_two()
    {
        Assert.Equal("1,250", AppCulture.FormatMoney(1250m, Currency.IQD));
        Assert.Equal("2.50", AppCulture.FormatMoney(2.5m, Currency.USD));
    }
}

public class ProductMathTests
{
    [Fact]
    public void Equivalent_quantities_are_converted_to_and_from_the_base_unit()
    {
        var baseQuantity = ProductMath.ToBaseQuantity(10, 20);
        Assert.Equal(200m, baseQuantity);
        Assert.Equal(2.5m, ProductMath.FromBaseQuantity(baseQuantity, 80));
    }

    [Fact]
    public void Unit_prices_scale_by_factor_and_manual_margin_uses_base_cost()
    {
        Assert.Equal(1000m, ProductMath.ConvertUnitPrice(80000, 80, 1));
        Assert.Equal(80000m, ProductMath.SalePriceForMargin(1000, 7900));
        Assert.Equal(7900m, ProductMath.MarginPercent(1000, 80000));
    }

    [Fact]
    public void Currency_conversion_requires_a_positive_rate_and_rounds_to_four_places()
    {
        Assert.Equal(12.3457m, ProductMath.ConvertCurrency(15000, Currency.IQD, Currency.USD, 1215));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ProductMath.ConvertCurrency(1, Currency.IQD, Currency.USD, 0));
    }
}

/// <summary>Checks on the EF model itself; no database connection needed.</summary>
public class ModelTests
{
    private static readonly AppDbContext Db = new(AppDbContextFactory.BuildOptions("Server=.;Database=none;Integrated Security=true"));

    [Fact]
    public void No_foreign_key_cascades()
    {
        var cascading = Db.Model.GetEntityTypes().SelectMany(t => t.GetForeignKeys())
            .Where(fk => fk.DeleteBehavior != DeleteBehavior.Restrict)
            .Select(fk => $"{fk.DeclaringEntityType.ClrType.Name}->{fk.PrincipalEntityType.ClrType.Name}").ToList();
        Assert.Empty(cascading);
    }

    [Fact]
    public void Every_decimal_is_18_4()
    {
        var wrong = Db.Model.GetEntityTypes().SelectMany(t => t.GetProperties())
            .Where(p => Nullable.GetUnderlyingType(p.ClrType) == typeof(decimal) || p.ClrType == typeof(decimal))
            .Where(p => p.GetPrecision() != 18 || p.GetScale() != 4)
            .Select(p => $"{p.DeclaringType.ClrType.Name}.{p.Name}").ToList();
        Assert.Empty(wrong);
    }
}
