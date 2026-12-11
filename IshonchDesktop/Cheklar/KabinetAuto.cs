using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IshonchDesktop.Crm;
using IshonchDesktop.Models;

namespace IshonchDesktop.Cheklar;

/// <summary>
/// «Soliq kabineti» avtomatik yangilash: saqlangan firmalar (ERI kalit + kalit paroli) va yangilash vaqtlari.
/// Parollar %APPDATA%\Ishonch\kabinet-avto.json da DPAPI (faqat shu Windows foydalanuvchisi) bilan shifrlangan holda turadi.
/// Belgilangan vaqtda har bir yoqilgan firma uchun: kalit yuklanadi (parol E-IMZO oynasiga o'zi kiritiladi), my.soliq.uz ga
/// kiriladi, ma'lumotlar olinib keshga yoziladi. Faqat o'qiladi — soliq tomoniga hech narsa yuborilmaydi.
/// </summary>
public static class KabinetAuto
{
    public sealed class Firm
    {
        public string Serial { get; set; } = "";   // ERI sertifikat raqami (kalitni topish uchun)
        public string Title { get; set; } = "";
        public string Tin { get; set; } = "";
        public string File { get; set; } = "";      // E-IMZO dagi kalit fayli nomi (parol shu fayl uchun)
        public string Pw { get; set; } = "";        // DPAPI(base64); bo'sh — parol saqlanmagan
        public bool On { get; set; } = true;
        public string LastRun { get; set; } = "";
        public string LastResult { get; set; } = "";
    }

    public sealed class Settings
    {
        public bool Enabled { get; set; }
        public bool Remember6h { get; set; } = true;   // E-IMZO oynasida «Запомнить на 6 час.» belgisi
        public List<string> Times { get; set; } = ["08:00"];
        public List<Firm> Firms { get; set; } = [];
        public Dictionary<string, string> DidoxPw { get; set; } = [];   // STIR → DPAPI(Didox login paroli; login — STIR)
        public Dictionary<string, string> TinPw { get; set; } = [];   // STIR → DPAPI(parol): kalit hali ulanmagan firmalar uchun ham
        public List<string> Hidden { get; set; } = [];   // «doim ishlatiladi» belgisi olingan kalitlar (serial) — dasturda ko'rinmaydi
        public string LastSlot { get; set; } = "";  // oxirgi ishlagan "yyyy-MM-dd HH:mm"
    }

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Ishonch.KabinetAvto.v1");
    static readonly object lk = new();
    static string FilePath => Path.Combine(Paths.AppData, "kabinet-avto.json");
    static Settings? cur;
    static System.Threading.Timer? timer;
    static volatile bool running;
    static string runStatus = "";
    static CancellationTokenSource? runCts;

    public static Settings Get()
    {
        lock (lk)
        {
            if (cur is not null) return cur;
            try { if (File.Exists(FilePath)) cur = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)); }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { Log.Write("kabinet-avto o'qilmadi: " + e.GetType().Name); }
            return cur ??= new Settings();
        }
    }

    static void Save()
    {
        lock (lk)
        {
            try { File.WriteAllText(FilePath, JsonSerializer.Serialize(Get(), new JsonSerializerOptions { WriteIndented = true })); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("kabinet-avto yozilmadi: " + e.GetType().Name); }
        }
    }

    static string Protect(string s) => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), Entropy, DataProtectionScope.CurrentUser));

    static string? Unprotect(string b64)
    {
        if (b64.Length == 0) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(b64), Entropy, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
    }

    /// <summary>Firma STIRi bo'yicha kalit paroli (kalit E-IMZO da hali ko'rinmasa ham saqlanadi). Bo'sh — o'chiradi.</summary>
    public static void SetTinPassword(string tin, string password)
    {
        lock (lk)
        {
            if (password.Length > 0) Get().TinPw[tin] = Protect(password); else Get().TinPw.Remove(tin);
            Save();
        }
    }

    public static void SetDidoxPassword(string tin, string password)
    {
        lock (lk)
        {
            if (password.Length > 0) Get().DidoxPw[tin] = Protect(password); else Get().DidoxPw.Remove(tin);
            Save();
        }
    }

    public static string? DidoxPassword(string tin) { lock (lk) return Get().DidoxPw.TryGetValue(tin, out var e) ? Unprotect(e) : null; }

    public static bool HasDidoxPassword(string tin) { lock (lk) return Get().DidoxPw.ContainsKey(tin); }

    public static bool HasTinPassword(string tin) { lock (lk) return Get().TinPw.ContainsKey(tin) || Get().Firms.Any(f => f.Tin == tin && f.Pw.Length > 0); }

    public static bool IsHidden(string serial) { lock (lk) return Get().Hidden.Contains(serial); }

    public static void SetActive(string serial, bool active)
    {
        lock (lk)
        {
            var h = Get().Hidden;
            if (active) h.RemoveAll(x => x == serial); else if (!h.Contains(serial)) h.Add(serial);
            Save();
        }
    }

    /// <summary>E-IMZO oynasiga kiritish uchun shu kalitning saqlangan paroli.</summary>
    public static string? PasswordFor(EImzoCert c)
    {
        lock (lk)
        {
            if (Get().Firms.FirstOrDefault(f => f.Serial == c.Serial) is { } f && Unprotect(f.Pw) is { } p) return p;
            return c.OrgTin.Length > 0 && Get().TinPw.TryGetValue(c.OrgTin, out var e) ? Unprotect(e) : null;
        }
    }

    // ---- UI uchun ------------------------------------------------------------------------------------

    public static object Snapshot()
    {
        lock (lk)
        {
            var s = Get();
            return new
            {
                enabled = s.Enabled, remember6h = s.Remember6h, times = s.Times, running, status = runStatus,
                firms = s.Firms.Select(f => new { serial = f.Serial, title = f.Title, tin = f.Tin, file = f.File, hasPw = f.Pw.Length > 0, on = f.On, lastRun = f.LastRun, lastResult = f.LastResult }),
            };
        }
    }

    public static void SetEnabled(bool on, IEnumerable<string> times, bool remember6h)
    {
        lock (lk)
        {
            var s = Get();
            s.Enabled = on;
            s.Remember6h = remember6h;
            var list = times.Select(t => t.Trim()).Where(t => TimeSpan.TryParseExact(t, "hh\\:mm", null, out _)).Distinct().OrderBy(t => t).ToList();
            s.Times = list.Count > 0 ? list : ["08:00"];
            Save();
        }
    }

    /// <summary>Firmani ro'yxatga qo'shadi/yangilaydi. password null — o'zgarmaydi, bo'sh — o'chiriladi.</summary>
    public static void SetFirm(EImzoCert c, string title, bool on, string? password)
    {
        lock (lk)
        {
            var s = Get();
            var f = s.Firms.FirstOrDefault(x => x.Serial == c.Serial);
            if (f is null) s.Firms.Add(f = new Firm { Serial = c.Serial });
            f.Title = title;
            f.File = c.Name;
            f.Tin = c.OrgTin.Length > 0 ? c.OrgTin : c.Pinfl;
            f.On = on;
            if (password is not null) f.Pw = password.Length > 0 ? Protect(password) : "";
            Save();
        }
    }

    public static void RemoveFirm(string serial)
    {
        lock (lk) { Get().Firms.RemoveAll(f => f.Serial == serial); Save(); }
    }

    // ---- reja ----------------------------------------------------------------------------------------

    /// <summary>Dastur ishga tushganda: saqlangan parollarni E-IMZO bilan bog'laydi va rejalovchini yoqadi.</summary>
    public static void Start()
    {
        EImzoClient.PasswordFor = PasswordFor;
        EImzoClient.IsHidden = IsHidden;
        DidoxContracts.LoginPassword = DidoxPassword;
        // pub291 da Excel/«Firma qo'shish» parollari «kalit paroli» sifatida yozilgan edi — Didox paroliga ko'chiriladi
        lock (lk)
        {
            var s = Get();
            if (s.TinPw.Count > 0) { foreach (var (t, v) in s.TinPw) s.DidoxPw.TryAdd(t, v); s.TinPw.Clear(); Save(); }
        }
        EImzoClient.RememberSixHours = () => Get().Remember6h;
        timer ??= new System.Threading.Timer(_ => Tick(), null, TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30));
    }

    static void Tick()
    {
        try
        {
            var s = Get();
            if (!s.Enabled || running || s.Firms.Count(f => f.On && f.Pw.Length > 0) == 0) return;
            var now = DateTime.Now;
            foreach (var t in s.Times)
            {
                if (!TimeSpan.TryParseExact(t, "hh\\:mm", null, out var ts)) continue;
                var slot = now.Date.Add(ts);
                var key = slot.ToString("yyyy-MM-dd HH:mm");
                // vaqti kelgan va shu vaqt hali ishlamagan (kompyuter o'sha payt o'chiq bo'lsa, yoqilganda 3 soat ichida bajariladi)
                if (now >= slot && now - slot < TimeSpan.FromHours(3) && string.CompareOrdinal(s.LastSlot, key) < 0)
                {
                    lock (lk) { s.LastSlot = key; Save(); }
                    _ = RunAllAsync();
                    return;
                }
            }
        }
        catch (Exception e) { Log.Error("kabinet-avto.tick", e); }
    }

    public static bool Running => running;

    public static void Cancel() => runCts?.Cancel();

    /// <summary>Hozir ishga tushirish (serial berilsa — faqat shu firma).</summary>
    public static bool RunNow(IEnumerable<string>? serials = null)
    {
        if (running) return false;
        var set = serials?.Where(x => x.Length > 0).ToHashSet();
        _ = RunAllAsync(set is { Count: > 0 } ? set : null);
        return true;
    }

    static async Task RunAllAsync(HashSet<string>? only = null)
    {
        if (running) return;
        running = true;
        runCts = new CancellationTokenSource();
        var ct = runCts.Token;
        try
        {
            runStatus = "E-IMZO dan kalitlar olinmoqda...";
            var certs = await EImzoClient.ListAsync();
            List<Firm> todo;
            lock (lk) todo = Get().Firms.Where(f => (only is null ? f.On : only.Contains(f.Serial)) && f.Pw.Length > 0).ToList();
            foreach (var f in todo)
            {
                if (ct.IsCancellationRequested) break;
                string result;
                var cert = certs.FirstOrDefault(c => c.Serial == f.Serial);
                if (cert is null) result = "Kalit topilmadi (E-IMZO da yo'q)";
                else if (cert.IsExpired(DateTime.Now)) result = "Kalit muddati o'tgan";
                else
                {
                    runStatus = $"{f.Title}: yangilanmoqda...";
                    try
                    {
                        using var host = new SoliqCabinetHost();
                        await host.AutoRefreshAsync(cert, m => runStatus = $"{f.Title}: {m}", ct);
                        result = "Yangilandi";
                    }
                    catch (OperationCanceledException) { result = "To'xtatildi"; }
                    catch (Exception e)
                    {
                        result = e is EImzoException or SoliqChecksException or HttpRequestException ? e.Message : e.GetType().Name + ": " + e.Message;
                        if (e is not (EImzoException or SoliqChecksException)) Log.Error("kabinet-avto.run", e);
                    }
                }
                lock (lk) { f.LastRun = DateTime.Now.ToString("dd.MM.yyyy HH:mm"); f.LastResult = result; Save(); }
            }
        }
        catch (Exception e)
        {
            Log.Error("kabinet-avto", e);
            lock (lk) foreach (var f in Get().Firms.Where(x => x.On)) { f.LastRun = DateTime.Now.ToString("dd.MM.yyyy HH:mm"); f.LastResult = e.Message; }
            Save();
        }
        finally { running = false; runStatus = ""; }
    }
}
