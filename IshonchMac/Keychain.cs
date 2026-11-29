using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace IshonchMac;

/// <summary>
/// Maxfiy qiymatlar (1C paroli, AI kaliti, Telegram tokeni): AES-GCM bilan shifrlanadi, kalit macOS Keychain da
/// (xizmat «Ishonch», hisob «master»). settings.json ga faqat shifrlangan matn yoziladi; boshqa foydalanuvchi ocholmaydi.
/// </summary>
static class Keychain
{
    const string Service = "Ishonch";
    const string Account = "master";
    static byte[]? key;
    static readonly object Sync = new();

    static byte[] Key()
    {
        lock (Sync)
        {
            if (key is not null) return key;
            var existing = Run("find-generic-password", "-s", Service, "-a", Account, "-w");
            if (existing is { Length: > 0 })
                try { return key = Convert.FromBase64String(existing.Trim()); } catch (FormatException) { }
            var fresh = RandomNumberGenerator.GetBytes(32);
            Run("add-generic-password", "-U", "-s", Service, "-a", Account, "-l", "Ishonch (maxfiy kalit)", "-w", Convert.ToBase64String(fresh));
            return key = fresh;
        }
    }

    static string? Run(params string[] args)
    {
        var psi = new ProcessStartInfo("/usr/bin/security") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(10_000);
        return p.ExitCode == 0 ? output : null;
    }

    public static string Protect(string plain, byte[] purpose)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var data = Encoding.UTF8.GetBytes(plain);
        var cipher = new byte[data.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(Key(), 16)) aes.Encrypt(nonce, data, cipher, tag, purpose);
        return "mac1:" + Convert.ToBase64String([.. nonce, .. tag, .. cipher]);
    }

    public static string? Unprotect(string? enc, byte[] purpose)
    {
        if (enc is not { Length: > 5 } || !enc.StartsWith("mac1:", StringComparison.Ordinal)) return null; // Windows (DPAPI) yozuvi — bu yerda ochilmaydi
        try
        {
            var raw = Convert.FromBase64String(enc[5..]);
            var plain = new byte[raw.Length - 28];
            using var aes = new AesGcm(Key(), 16);
            aes.Decrypt(raw.AsSpan(0, 12), raw.AsSpan(28), raw.AsSpan(12, 16), plain, purpose);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException) { return null; }
    }
}
