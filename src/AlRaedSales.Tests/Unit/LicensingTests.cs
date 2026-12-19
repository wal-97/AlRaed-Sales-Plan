using System.Security.Cryptography;
using Utility;

namespace AlRaedSales.Tests.Unit;

/// <summary>Activation keys (signed machine codes) and the 7-day trial with its stamps.</summary>
public class LicensingTests
{
    private static (string Private, string Public) NewPair()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (Convert.ToBase64String(ec.ExportPkcs8PrivateKey()), Convert.ToBase64String(ec.ExportSubjectPublicKeyInfo()));
    }

    [Fact]
    public void Machine_code_is_stable_grouped_and_differs_between_machines()
    {
        var a = Licensing.MachineCode("3f2a7c1e-0000-4b1a-9d2e-1234567890ab");
        Assert.Equal(a, Licensing.MachineCode(" 3F2A7C1E-0000-4B1A-9D2E-1234567890AB "));
        Assert.Matches("^[0-9A-HJKMNP-TV-Z]{4}(-[0-9A-HJKMNP-TV-Z]{4}){3}$", a);
        Assert.NotEqual(a, Licensing.MachineCode("3f2a7c1e-0000-4b1a-9d2e-1234567890ac"));
    }

    [Fact]
    public void A_key_works_for_its_machine_only_and_survives_how_it_is_typed()
    {
        var (priv, pub) = NewPair();
        var code = Licensing.MachineCode("machine-1");
        var key = Licensing.Sign(priv, code);

        Assert.True(Licensing.Verify(code, key, pub));
        Assert.True(Licensing.Verify(code.ToLowerInvariant().Replace("-", " "), " " + key.ToLowerInvariant().Replace("-", "") + "\n", pub));
        Assert.False(Licensing.Verify(Licensing.MachineCode("machine-2"), key, pub));
        Assert.False(Licensing.Verify(code, key, NewPair().Public)); // made with another private key
    }

    [Fact]
    public void A_changed_short_or_empty_key_is_refused()
    {
        var (priv, pub) = NewPair();
        var code = Licensing.MachineCode("machine-1");
        var key = Licensing.Sign(priv, code);
        var flipped = (key[0] == 'A' ? 'B' : 'A') + key[1..];

        Assert.False(Licensing.Verify(code, flipped, pub));
        Assert.False(Licensing.Verify(code, key[..^6], pub));
        Assert.False(Licensing.Verify(code, key + "77777", pub));
        Assert.False(Licensing.Verify(code, "", pub));
        Assert.False(Licensing.Verify(code, "not a key!", pub));
    }

    [Fact]
    public void The_built_in_public_key_is_a_valid_P256_key()
    {
        using var ec = ECDsa.Create();
        ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(Licensing.PublicKey), out _);
        Assert.Equal(256, ec.KeySize);
        Assert.False(Licensing.Verify(Licensing.MachineCode("x"), Licensing.Sign(NewPair().Private, Licensing.MachineCode("x"))));
    }

    private sealed class Store : Licensing.ITrialStore
    {
        public List<string?> Stamps = [];
        public DateTime? InstalledOn { get; set; }
        public IReadOnlyList<string?> ReadStamps() => Stamps;
        public void WriteStamp(string stamp) => Stamps = [stamp, stamp, stamp];
    }

    private static readonly string Code = Licensing.MachineCode("machine-1");
    private static readonly DateTime Day0 = new(2026, 12, 19, 10, 0, 0);

    [Fact]
    public void Trial_counts_seven_days_from_the_first_run()
    {
        var store = new Store();
        var first = Licensing.Evaluate(Code, store, Day0);
        Assert.Equal(7, first.DaysLeft);
        Assert.False(first.Expired);
        Assert.Equal(3, store.Stamps.Count);

        Assert.Equal(7, Licensing.Evaluate(Code, store, Day0.AddHours(23)).DaysLeft);
        Assert.Equal(6, Licensing.Evaluate(Code, store, Day0.AddDays(1)).DaysLeft);
        Assert.Equal(1, Licensing.Evaluate(Code, store, Day0.AddDays(6.9)).DaysLeft);
        var over = Licensing.Evaluate(Code, store, Day0.AddDays(7));
        Assert.True(over.Expired);
        Assert.False(over.Tampered);
        Assert.Equal(0, Licensing.Evaluate(Code, store, Day0.AddDays(40)).DaysLeft);
    }

    [Fact]
    public void Deleting_one_stamp_keeps_the_start_and_the_install_date_can_only_shorten_the_trial()
    {
        var store = new Store();
        Licensing.Evaluate(Code, store, Day0);
        store.Stamps = [null, store.Stamps[1], null];
        Assert.Equal(4, Licensing.Evaluate(Code, store, Day0.AddDays(3)).DaysLeft);

        var fresh = new Store { InstalledOn = Day0.Date.AddDays(-5) };
        Assert.Equal(2, Licensing.Evaluate(Code, fresh, Day0).DaysLeft);
        var future = new Store { InstalledOn = Day0.AddDays(30) }; // an install date in the future is ignored
        Assert.Equal(7, Licensing.Evaluate(Code, future, Day0).DaysLeft);
    }

    [Fact]
    public void An_edited_or_foreign_stamp_or_a_clock_set_back_ends_the_trial()
    {
        var store = new Store();
        Licensing.Evaluate(Code, store, Day0);
        var good = store.Stamps[0]!;
        var parts = good.Split('|');

        var edited = new Store { Stamps = [$"1|{Day0.AddDays(5).Ticks}|{parts[2]}|{parts[3]}"] };
        Assert.True(Licensing.Evaluate(Code, edited, Day0.AddDays(5)).Tampered);

        var foreign = new Store { Stamps = [Licensing.Stamp(Licensing.MachineCode("machine-2"), Day0, Day0)] };
        Assert.True(Licensing.Evaluate(Code, foreign, Day0).Tampered);

        Licensing.Evaluate(Code, store, Day0.AddDays(3));
        var back = Licensing.Evaluate(Code, store, Day0.AddDays(1));
        Assert.True(back.Tampered);
        Assert.True(back.Expired);

        var garbage = new Store { Stamps = ["hello"] };
        Assert.True(Licensing.Evaluate(Code, garbage, Day0).Tampered);
    }
}
