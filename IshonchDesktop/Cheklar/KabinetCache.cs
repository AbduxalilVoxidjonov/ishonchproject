using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using IshonchDesktop.Models;

namespace IshonchDesktop.Cheklar;

/// <summary>
/// «Soliq kabineti» keshi: har STIR uchun bo'limlar ma'lumoti (JSON), olingan vaqti va o'zgarish belgisi (signature).
/// %APPDATA%\Ishonch\kabinet-kesh\{STIR}.dat — DPAPI CurrentUser bilan shifrlangan. Token va cookie'lar bu yerga yozilmaydi.
/// </summary>
public sealed class KabinetCache
{
    public sealed class Entry
    {
        public string Json { get; set; } = "null";
        public DateTime At { get; set; }
        public string Sig { get; set; } = "";
        public JsonNode? Data() { try { return JsonNode.Parse(Json); } catch (JsonException) { return null; } }
    }

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Ishonch.Kabinet.Kesh.v1");
    public static string Dir { get; set; } = Path.Combine(Paths.AppData, "kabinet-kesh");

    readonly string dir;
    readonly string file;
    readonly Dictionary<string, Entry> map;
    readonly object lk = new();

    public string Tin { get; }

    KabinetCache(string tin, Dictionary<string, Entry> map, string dir)
    {
        Tin = tin;
        this.map = map;
        this.dir = dir;
        file = Path.Combine(dir, Safe(tin) + ".dat");
    }

    static string Safe(string tin) => new string(tin.Where(char.IsLetterOrDigit).ToArray()) is { Length: > 0 } s ? s : "firma";

    /// <param name="dir">Boshqa bo'lim (masalan, Ijara) o'z papkasini beradi — Soliq kabineti keshi bilan aralashmaydi.</param>
    public static KabinetCache Load(string tin, string? dir = null)
    {
        dir ??= Dir;
        var path = Path.Combine(dir, Safe(tin) + ".dat");
        try
        {
            if (File.Exists(path))
            {
                var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
                var m = JsonSerializer.Deserialize<Dictionary<string, Entry>>(plain);
                if (m is not null) return new KabinetCache(tin, m, dir);
            }
        }
        catch (Exception e) when (e is IOException or CryptographicException or JsonException or UnauthorizedAccessException)
        {
            Log.Write("kabinet kesh o'qilmadi: " + e.GetType().Name);
        }
        return new KabinetCache(tin, [], dir);
    }

    public Entry? Get(string key) { lock (lk) return map.GetValueOrDefault(key); }

    public IEnumerable<string> Keys { get { lock (lk) return map.Keys.ToList(); } }

    /// <summary>Ma'lumot belgisi: JSON ning qisqa xeshi (ma'lumot o'zgarganini bilish uchun).</summary>
    public static string Hash(JsonNode? data) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data?.ToJsonString() ?? "null")))[..16];

    public void Set(string key, JsonNode? data, string sig)
    {
        lock (lk) map[key] = new Entry { Json = data?.ToJsonString() ?? "null", At = DateTime.Now, Sig = sig };
        Save();
    }

    /// <summary>Ma'lumot o'zgarmagan — faqat tekshirilgan vaqt yangilanadi.</summary>
    public void Touch(string key)
    {
        lock (lk) { if (map.TryGetValue(key, out var e)) e.At = DateTime.Now; else return; }
        Save();
    }

    readonly object saveLk = new();

    void Save()
    {
        lock (saveLk) try
        {
            byte[] plain;
            lock (lk) plain = JsonSerializer.SerializeToUtf8Bytes(map);
            Directory.CreateDirectory(dir);
            var tmp = file + ".part";
            File.WriteAllBytes(tmp, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Log.Write("kabinet kesh saqlanmadi: " + e.GetType().Name);
        }
    }
}
