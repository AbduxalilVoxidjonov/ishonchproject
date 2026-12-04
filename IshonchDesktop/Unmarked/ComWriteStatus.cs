using System.Text.Json;
using IshonchDesktop.Models;

namespace IshonchDesktop.Unmarked;

/// <summary>
/// Har baza uchun oxirgi tekshiruv: COM orqali yozsa bo'ladimi (1C konfiguratsiyasi versiyasi bilan).
/// Yangi konfiguratsiyalarda (masalan, 3.0.64) «ВыполнитьВБезопасномРежиме» yozganlarni bekor qiladi — ular «yozolmaydi» deb belgilanadi.
/// Baza tanlash oynasida ko'rsatiladi; har «Boshlash» da yangilanadi.
/// </summary>
public static class ComWriteStatus
{
    public sealed record Entry(string Version, bool Blocked, DateTime Checked);

    static readonly object Gate = new();
    static string FilePath => Path.Combine(Paths.AppData, "com-write-check.json");

    static Dictionary<string, Entry> Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(FilePath)) ?? new()
                : new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public static Entry? Get(BaseEntry b)
    {
        lock (Gate) return Load().GetValueOrDefault(b.ProfileKey);
    }

    public static void Set(BaseEntry b, string version, bool blocked)
    {
        lock (Gate)
        {
            var all = Load();
            all[b.ProfileKey] = new Entry(version, blocked, DateTime.Now);
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true })); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("COM holatini saqlab bo'lmadi: " + e.Message); }
        }
    }
}
