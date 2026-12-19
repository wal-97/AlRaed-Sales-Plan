using System.Security.Cryptography;
using System.Text;

namespace Utility;

/// <summary>
/// Activation keys and the trial period. A key is an ECDSA P-256 signature of this machine's code, made by the key
/// generator (AlRaedSales.KeyGen) with the private key that never leaves the developer's machine; the program holds
/// only the public key, so it can check a key but cannot make one.
/// </summary>
public static class Licensing
{
    public const int TrialDays = 7;

    /// <summary>The public half of the signing key (SubjectPublicKeyInfo). Changing it invalidates every key issued.</summary>
    public const string PublicKey =
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAELj3ulhyxt4lI7IGNetBPaZ4Pn4cMfwbvik7VDyJCz33yBHLZupFTLq60/hUKQ1cnYWA9t/pIe90ODl2TLLHeQQ==";

    // Crockford base32: no I, L, O or U, so a code read aloud or typed by hand is not mistaken.
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>A 16-character code (XXXX-XXXX-XXXX-XXXX) from the Windows machine id; the same machine always gives the same code.</summary>
    public static string MachineCode(string machineId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("AlRaedSales|" + machineId.Trim().ToUpperInvariant()));
        return Group(Base32(hash.AsSpan(0, 10)), 4);
    }

    /// <summary>Upper case, without separators or spaces; the letters Crockford reads as digits are mapped.</summary>
    public static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.ToUpperInvariant())
        {
            var c = ch switch { 'O' => '0', 'I' or 'L' => '1', _ => ch };
            if (Alphabet.Contains(c)) sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Signs a machine code with the private key (PKCS#8, base64). Used by the key generator only.</summary>
    public static string Sign(string privateKeyBase64, string machineCode)
    {
        using var ec = ECDsa.Create();
        ec.ImportPkcs8PrivateKey(Convert.FromBase64String(privateKeyBase64.Trim()), out _);
        return Group(Base32(ec.SignData(Message(machineCode), HashAlgorithmName.SHA256)), 5);
    }

    /// <summary>True when <paramref name="key"/> was made for <paramref name="machineCode"/> with the private key matching <paramref name="publicKey"/>.</summary>
    public static bool Verify(string machineCode, string key, string publicKey = PublicKey)
    {
        if (string.IsNullOrWhiteSpace(machineCode) || string.IsNullOrWhiteSpace(key)) return false;
        var signature = FromBase32(Normalize(key));
        if (signature is not { Length: 64 }) return false;
        using var ec = ECDsa.Create();
        ec.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        return ec.VerifyData(Message(machineCode), signature, HashAlgorithmName.SHA256);
    }

    /// <summary>The public key of a private key, to check that the generator's key matches the program.</summary>
    public static string PublicKeyOf(string privateKeyBase64)
    {
        using var ec = ECDsa.Create();
        ec.ImportPkcs8PrivateKey(Convert.FromBase64String(privateKeyBase64.Trim()), out _);
        return Convert.ToBase64String(ec.ExportSubjectPublicKeyInfo());
    }

    private static byte[] Message(string machineCode) => Encoding.ASCII.GetBytes("ALRAED-1|" + Normalize(machineCode));

    // ---- trial ----

    /// <summary>
    /// Where the trial start is kept. Each place holds one stamp (start and last-seen time, with a check code);
    /// <see cref="InstalledOn"/> is the date the installer wrote, which can only make the trial shorter.
    /// </summary>
    public interface ITrialStore
    {
        IReadOnlyList<string?> ReadStamps();
        void WriteStamp(string stamp);
        DateTime? InstalledOn { get; }
    }

    public sealed record TrialStatus(DateTime Start, int DaysLeft, bool Tampered)
    {
        public bool Expired => DaysLeft <= 0;
    }

    /// <summary>
    /// Reads the stamps, takes the earliest start, refreshes every place, and counts the days left. A stamp that was
    /// edited, or a clock set back more than a day before the last time seen, ends the trial.
    /// </summary>
    public static TrialStatus Evaluate(string machineCode, ITrialStore store, DateTime now)
    {
        DateTime? start = null, last = null;
        var tampered = false;
        foreach (var stamp in store.ReadStamps())
        {
            if (string.IsNullOrWhiteSpace(stamp)) continue;
            if (!TryParseStamp(machineCode, stamp, out var s, out var l)) { tampered = true; continue; }
            start = start is null || s < start ? s : start;
            last = last is null || l > last ? l : last;
        }
        if (store.InstalledOn is { } installed && installed <= now && (start is null || installed < start)) start = installed;
        start ??= now;
        if (start > now.AddDays(1) || last > now.AddDays(1)) tampered = true; // the clock was set back
        if (tampered) return new TrialStatus(start.Value, 0, true);

        store.WriteStamp(Stamp(machineCode, start.Value, last is { } l2 && l2 > now ? l2 : now));
        var used = (int)Math.Floor((now - start.Value).TotalDays);
        return new TrialStatus(start.Value, Math.Clamp(TrialDays - used, 0, TrialDays), false);
    }

    public static string Stamp(string machineCode, DateTime start, DateTime lastSeen)
    {
        var body = $"1|{start.Ticks}|{lastSeen.Ticks}";
        return body + "|" + Mac(machineCode, body);
    }

    private static bool TryParseStamp(string machineCode, string stamp, out DateTime start, out DateTime last)
    {
        start = last = default;
        var parts = stamp.Trim().Split('|');
        if (parts.Length != 4 || parts[0] != "1") return false;
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Mac(machineCode, string.Join('|', parts[..3]))),
                Encoding.ASCII.GetBytes(parts[3]))) return false;
        if (!long.TryParse(parts[1], out var s) || !long.TryParse(parts[2], out var l)) return false;
        if (s < DateTime.MinValue.Ticks || s > DateTime.MaxValue.Ticks || l < DateTime.MinValue.Ticks || l > DateTime.MaxValue.Ticks) return false;
        start = new DateTime(s);
        last = new DateTime(l);
        return true;
    }

    // Binds a stamp to this machine, so one copied from another machine or edited by hand is refused.
    private static string Mac(string machineCode, string body) =>
        Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes("AlRaed.Trial|" + Normalize(machineCode)), Encoding.UTF8.GetBytes(body)))[..22];

    // ---- base32 ----

    private static string Base32(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5) { sb.Append(Alphabet[(buffer >> (bits - 5)) & 31]); bits -= 5; }
            buffer &= (1 << bits) - 1; // keep only the bits not written yet
        }
        if (bits > 0) sb.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    private static byte[]? FromBase32(string text)
    {
        var bytes = new List<byte>(text.Length * 5 / 8);
        int buffer = 0, bits = 0;
        foreach (var c in text)
        {
            var v = Alphabet.IndexOf(c);
            if (v < 0) return null;
            buffer = (buffer << 5) | v;
            bits += 5;
            if (bits >= 8) { bytes.Add((byte)(buffer >> (bits - 8))); bits -= 8; }
            buffer &= (1 << bits) - 1;
        }
        return bytes.ToArray();
    }

    private static string Group(string text, int size) =>
        string.Join('-', Enumerable.Range(0, (text.Length + size - 1) / size).Select(i => text.Substring(i * size, Math.Min(size, text.Length - i * size))));
}
