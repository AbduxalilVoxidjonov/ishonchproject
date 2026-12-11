using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using IshonchDesktop.Models;

namespace IshonchDesktop.Crm;

/// <summary>Didox'dagi shartnoma (CRM «Шартнома яратиш» oynasi uchun kerakli maydonlar).</summary>
public sealed record DidoxContract(
    string DocId, string Number, string Date, string ExpireDate, string Status,
    string PartnerName, string PartnerTin, string PartnerAccount, string PartnerMfo,
    string FirmAccount, decimal Sum, string Purpose, string Note = "", bool SumIsDefault = false, string FirmMfo = "",
    string ContractText = "", string InvoiceGoods = "",
    // Maqsad qayerdan: «shartnoma» (PurposeSource — shartnomadagi so'zma-so'z parcha) yoki «faktura»
    string PurposeSource = "", string PurposeOrigin = "",
    // Hujjat tomonlari: yuboruvchi (hujjatni tuzgan) va qabul qiluvchi — CRM oynasi yonidagi panel uchun
    DidoxParty? Sender = null, DidoxParty? Receiver = null);

/// <summary>Hujjat tomoni rekvizitlari (Didox ma'lumotidan). Ours — bizning firma (hamkor emas).</summary>
public sealed record DidoxParty(string Name, string Tin, string Address = "", string Account = "", string Mfo = "",
    string Director = "", string Phone = "", bool Ours = false);

/// <summary>Foydalanuvchi kirishni o'zi to'xtatdi (kalit tanlamadi yoki E-IMZO parol oynasini yopdi) — boshqa firma sinalmaydi.</summary>
public sealed class DidoxLoginCancelledException : InvalidOperationException
{
    public DidoxLoginCancelledException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Didox'dan shartnomalarni FAQAT O'QIYDI (doctype 007 va erkin shakl 000) — Didox'da hech narsa o'zgartirilmaydi.
/// Kirish: har bir firmaning o'z sessiyasi (shu Windows foydalanuvchisi uchun DPAPI bilan saqlanadi); sessiya tugagan bo'lsa —
/// firmaning ERI kaliti bilan (E-IMZO, parol faqat E-IMZO oynasida kiritiladi). Parol bilan kirish YO'Q.
/// Token jurnalga chiqmaydi.
/// </summary>
public sealed partial class DidoxContracts
{
    const string Api = "https://api2.didox.uz";

    static DidoxContracts()
    {
        // Oldingi versiyalar saqlagan Didox paroli endi ishlatilmaydi — fayli o'chiriladi
        try { File.Delete(Path.Combine(Paths.AppData, "didox-parol.dat")); } catch { /* fayl yo'q yoki band */ }
    }
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    // Didox holatlari
    static readonly HashSet<int> Signed = new() { 3, 33, 180, 1170 };
    static readonly HashSet<int> Rejected = new() { 4, 130, 150, 170, 190, 1130, 1110, 1160, 1180, 1190, 1200, 1210 };
    static readonly HashSet<int> Deleted = new() { 5, 120, 555 };

    public sealed record Firm(string Tin, string Name);

    /// <summary>Firma nomini taqqoslash uchun: katta harf, lotin, qo'shtirnoq va MCHJ/ООО kabi qo'shimchalarsiz.</summary>
    /// <param name="keepParens">true — qavs ichidagi izoh ham nomning bir qismi (aniq taqqoslash).</param>
    public static string NormName(string s, bool keepParens = false)
    {
        s = Translit(s.ToUpperInvariant());
        // Bazalar ro'yxatidagi qavs ichidagi izoh («EVOLUTION NETWORKS (DONT WASTE TIME)») olib tashlanadi;
        // tutuq belgisi so'zni bo'lmaydi («FARG'ONA» = «FARGONA»)
        if (!keepParens) s = Regex.Replace(s, @"\([^)]*\)", " ");
        s = Regex.Replace(s, @"['`‘’ʻʼ]", "");
        s = Regex.Replace(s, @"[""«»“”.,()\-]", " ");
        s = Regex.Replace(s, @"\b(MCHJ|OOO|LLC|XK|QK|AJ)\b", " ");
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    static string Translit(string s)
    {
        var map = new Dictionary<char, string>
        {
            ['А'] = "A", ['Б'] = "B", ['В'] = "V", ['Г'] = "G", ['Д'] = "D", ['Е'] = "E", ['Ё'] = "YO", ['Ж'] = "J", ['З'] = "Z",
            ['И'] = "I", ['Й'] = "Y", ['К'] = "K", ['Л'] = "L", ['М'] = "M", ['Н'] = "N", ['О'] = "O", ['П'] = "P", ['Р'] = "R",
            ['С'] = "S", ['Т'] = "T", ['У'] = "U", ['Ф'] = "F", ['Х'] = "X", ['Ц'] = "TS", ['Ч'] = "CH", ['Ш'] = "SH", ['Щ'] = "SH",
            ['Ъ'] = "", ['Ы'] = "I", ['Ь'] = "", ['Э'] = "E", ['Ю'] = "YU", ['Я'] = "YA", ['Ў'] = "O", ['Қ'] = "Q", ['Ғ'] = "G", ['Ҳ'] = "H",
        };
        var sb = new StringBuilder();
        foreach (var ch in s) sb.Append(map.TryGetValue(ch, out var r) ? r : ch.ToString());
        return sb.ToString();
    }

    /// <summary>CRM'dagi firma nomi bo'yicha STIR: Ishonch bazalari ro'yxatidan (aniq mos nom).</summary>
    public static List<Firm> FindFirm(string crmName, IEnumerable<BaseEntry> bases)
    {
        var all = bases.Where(b => b.Inn.Trim().Length > 0).Select(b => new Firm(b.Inn.Trim(), b.Firm)).ToList();
        return FindFirm(crmName, all);
    }

    /// <summary>CRM'dagi firma nomi bo'yicha STIR: berilgan firmalar ro'yxatidan (aniq mos nom, so'ng taxminiy).</summary>
    public static List<Firm> FindFirm(string crmName, List<Firm> all)
    {
        var key = NormName(crmName);
        // Avval aniq nom (qavsdagi izoh bilan); topilmasa — izohsiz. Shunda «X (ANDIJON)» va «X (NAMANGAN)» aralashmaydi,
        // agar CRM nomi ulardan biriga aniq mos kelsa
        var strict = NormName(crmName, true);
        var hits = all.Where(f => NormName(f.Name, true) == strict).ToList();
        if (hits.Count == 0) hits = all.Where(f => NormName(f.Name) == key).ToList();
        if (hits.Count == 0) hits = FuzzyFirms(key, all);
        // Bir xil STIR bir nechta bazada bo'lishi mumkin
        return hits.GroupBy(f => f.Tin).Select(g => g.First()).ToList();
    }


    /// <summary>
    /// Aniq nom topilmaganda: CRM'da nom boshqacha yozilgan bo'lishi mumkin («MARKET BEAUTIFULL TRADE», «TECHNOLOGIY TRADE MARKET»,
    /// «NEXTLEVEL TRADE» — ro'yxatda «WE ARE OPENED (Next level trade)»). Bo'sh joysiz taqqoslanadi, qavsdagi izoh ham nom
    /// hisoblanadi; shunda ham topilmasa — 1-2 harf farqi, lekin faqat bitta STIRga mos kelsa (ikkilansa — topilmadi).
    /// </summary>
    static List<Firm> FuzzyFirms(string key, List<Firm> all)
    {
        static string Compact(string s) => s.Replace(" ", "");
        var want = Compact(key);
        if (want.Length < 6) return new();
        var cands = new List<(Firm f, string name)>();
        foreach (var f in all)
        {
            cands.Add((f, Compact(NormName(f.Name))));
            foreach (Match m in Regex.Matches(f.Name, @"\(([^)]*)\)"))
                if (Compact(NormName(m.Groups[1].Value)) is { Length: >= 6 } alias) cands.Add((f, alias));
        }
        var best = cands.Select(c => (c.f, d: Distance(want, c.name))).Where(x => x.d <= 2).ToList();
        if (best.Count == 0) return new();
        var min = best.Min(x => x.d);
        var hits = best.Where(x => x.d == min).Select(x => x.f).ToList();
        if (min > 0 && hits.Select(f => f.Tin).Distinct().Count() > 1) return new();
        Log.Write($"Didox firma: «{key}» taxminiy mos keldi -> {hits[0].Name} ({hits[0].Tin}), farq {min} harf");
        return hits;
    }

    /// <summary>Ikki satr orasidagi farq (Levenshtein): nechta harf qo'shish/o'chirish/almashtirish kerak.</summary>
    static int Distance(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 2) return 99;
        var prev = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var cur = new int[b.Length + 1];
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1], prev[j]) + 1, prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            prev = cur;
        }
        return prev[b.Length];
    }

    // ---- kirish -----------------------------------------------------------------------------

    async Task<bool> ValidAsync(string token)
    {
        try
        {
            using var r = await SendAsync(token, "/v2/documents?page=1&limit=1&owner=0");
            return r.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) && r.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }

    // ---- sessiyalar: har bir firma (STIR) uchun ALOHIDA ---------------------------------------------------
    // Didox'ga faqat ERI kalit (E-IMZO) bilan kiriladi — parol bilan kirish yo'q. Har bir firmaning sessiyasi o'z STIRi
    // ostida saqlanadi (shu Windows foydalanuvchisi uchun DPAPI bilan shifrlangan) va boshqa firmaga kirilganda o'chmaydi:
    // firmadan firmaga o'tilganda qayta kirilmaydi, sessiya Didox'da tugaganidagina (≈6 soat) kalit bilan yangilanadi.

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Ishonch.Didox.v1");
    public static string TokensFile { get; set; } = Path.Combine(Paths.AppData, "didox-sessiya.dat");

    /// <summary>Saqlangan sessiya: token, qachon olingani va qaysi kalit (sertifikat raqami) bilan.</summary>
    public sealed record SavedSession(string Token, DateTime? At = null, string? Key = null);

    /// <summary>Xotiradagi sessiya: token va oxirgi marta Didox'da tekshirilgan vaqt.</summary>
    sealed record Live(string Token, DateTime Checked);
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Live> Session = new(); // tin -> sessiya (har firma alohida)

    /// <summary>Yaqinda tekshirilgan sessiya qayta tekshirilmaydi (har bosishda ortiqcha so'rov ketmasin).</summary>
    static readonly TimeSpan Recheck = TimeSpan.FromMinutes(10);

    /// <summary>Kalit paroli kiritilmay yopilgan firmalar: keyingi urinishda kalit o'zi tanlanmaydi — ro'yxat chiqadi.</summary>
    static readonly HashSet<string> AskNext = new();

    /// <summary>Bir vaqtda faqat bitta kirish: ikki so'rov ketma-ket ikki E-IMZO oynasini ochmasin.</summary>
    static readonly SemaphoreSlim LoginGate = new(1, 1);

    /// <summary>
    /// Firma kaliti topilmaganda (yoki bir nechta bo'lganda) kalitni tanlash oynasi — UI dan beriladi.
    /// Argumentlar: firma, kalitlar ro'yxati (shu firmanikilari birinchi). null — bekor qilindi.
    /// </summary>
    public static Func<Firm, IReadOnlyList<EImzoCert>, Task<EImzoCert?>>? KeyPicker { get; set; }

    static string? ReadProtected(string path)
    {
        try { return File.Exists(path) ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser)) : null; }
        catch { return null; }
    }

    static void WriteProtected(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, ProtectedData.Protect(Encoding.UTF8.GetBytes(text), Entropy, DataProtectionScope.CurrentUser));
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>Saqlangan sessiyalar (STIR → sessiya). Eski ko'rinish (STIR → token) ham o'qiladi.</summary>
    public static Dictionary<string, SavedSession> SavedSessions()
    {
        var res = new Dictionary<string, SavedSession>();
        try
        {
            if (JsonNode.Parse(ReadProtected(TokensFile) ?? "{}") is not JsonObject root) return res;
            foreach (var (tin, v) in root)
            {
                if (v is JsonObject o)
                    res[tin] = new SavedSession(Str(o["token"]),
                        DateTime.TryParse(Str(o["at"]), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) ? at : null,
                        Str(o["key"]) is { Length: > 0 } k ? k : null);
                else if (v is not null) res[tin] = new SavedSession(Str(v));
            }
        }
        catch { /* buzilgan fayl — sessiyalar yo'q deb olinadi */ }
        return res;
    }

    static void WriteSessions(Dictionary<string, SavedSession> all)
    {
        var root = new JsonObject();
        foreach (var (tin, s) in all)
            root[tin] = new JsonObject { ["token"] = s.Token, ["at"] = s.At?.ToString("o", CultureInfo.InvariantCulture), ["key"] = s.Key };
        WriteProtected(TokensFile, root.ToJsonString());
    }

    /// <summary>Bitta firma sessiyasini saqlaydi — boshqa firmalarniki o'zgarmaydi.</summary>
    static readonly object SessFileLock = new();

    public static void SaveSession(string tin, string token, string? keySerial)
    {
        try
        {
            lock (SessFileLock)
            {
            var all = SavedSessions();
            all[tin] = new SavedSession(token, DateTime.UtcNow, keySerial ?? (all.TryGetValue(tin, out var old) ? old.Key : null));
            WriteSessions(all);
            }
        }
        catch (Exception e) { Log.Error("Didox sessiyasini saqlash", e); }
    }

    /// <summary>Shu firma uchun eslab qolingan kalit unutiladi (u bilan kirib bo'lmaganda) — keyingi safar qaytadan tanlanadi.</summary>
    static void ForgetKey(string tin)
    {
        try
        {
            var all = SavedSessions();
            if (!all.TryGetValue(tin, out var s) || s.Key is null) return;
            all[tin] = s with { Key = null };
            WriteSessions(all);
        }
        catch (Exception e) { Log.Error("Didox kalit tanlovini o'chirish", e); }
    }

    /// <summary>Hamma firmalar sessiyasi va tanlangan kalitlar unutiladi (menyudan): keyingi safar kalit qaytadan tanlanadi.</summary>
    public static void ForgetSessions()
    {
        Session.Clear();
        try { File.Delete(TokensFile); } catch { /* fayl yo'q */ }
        try { File.Delete(FirmKeysFile); } catch { /* fayl yo'q */ }
    }

    // ---- CRM firma nomi → STIR (kalit tanlanganda eslab qolinadi) ----------------------------------------
    // CRM'dagi firma nomi 1C bazalari ro'yxatida bo'lmasligi yoki boshqacha yozilgan bo'lishi mumkin: birinchi marta
    // E-IMZO kalitlari ro'yxatidan tanlanadi, STIR kalitdan olinadi va shu nom uchun eslab qolinadi.

    public static string FirmKeysFile { get; set; } = Path.Combine(Paths.AppData, "crm-firma-stir.json");

    static Dictionary<string, string> ReadFirmKeys()
    {
        try
        {
            return File.Exists(FirmKeysFile)
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FirmKeysFile)) ?? new()
                : new();
        }
        catch { return new(); }
    }

    /// <summary>Shu CRM nomi uchun oldin kalitdan tanlangan STIR (yo'q bo'lsa null).</summary>
    public static string? RememberedTin(string crmName) => ReadFirmKeys().TryGetValue(NormName(crmName, true), out var t) && t.Length > 0 ? t : null;

    public static void RememberTin(string crmName, string? tin)
    {
        try
        {
            var all = ReadFirmKeys();
            var key = NormName(crmName, true);
            if (tin is { Length: > 0 }) all[key] = tin; else if (!all.Remove(key)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(FirmKeysFile)!);
            File.WriteAllText(FirmKeysFile, JsonSerializer.Serialize(all));
        }
        catch (Exception e) { Log.Error("CRM firma STIRini eslab qolish", e); }
    }

    /// <summary>
    /// Tanlash oynasida oldindan belgilanadigan STIR: 1C bazalaridan bitta firma topilgan bo'lsa — uniki, aks holda
    /// kalitdagi tashkilot nomi CRM nomiga mos kelgan yagona STIR.
    /// </summary>
    public static string GuessTin(string crmName, IEnumerable<EImzoCert> certs, IReadOnlyList<Firm> found, DateTime now)
    {
        var live = certs.Where(c => !c.IsExpired(now) && c.OrgTin.Length > 0).ToList();
        var byBase = found.Select(f => f.Tin).Where(t => live.Any(c => c.OrgTin == t)).Distinct().ToList();
        if (byBase.Count == 1) return byBase[0];
        var strict = NormName(crmName, true);
        var tins = live.Where(c => NormName(c.Org, true) == strict).Select(c => c.OrgTin).Distinct().ToList();
        if (tins.Count == 0)
        {
            var key = NormName(crmName);
            tins = live.Where(c => NormName(c.Org) == key).Select(c => c.OrgTin).Distinct().ToList();
        }
        if (tins.Count == 0)
            tins = FuzzyFirms(NormName(crmName), live.Select(c => new Firm(c.OrgTin, c.Org)).ToList()).Select(f => f.Tin).Distinct().ToList();
        return tins.Count == 1 ? tins[0] : found.Count == 1 ? found[0].Tin : "";
    }

    /// <summary>Token ishlamay qolganda (401): xotiradan olib tashlanadi — keyingi so'rovda qayta kiriladi.</summary>
    /// <summary>Firma STIRi bo'yicha saqlangan Didox paroli (dastur ishga tushganda o'rnatiladi).</summary>
    public static Func<string, string?>? LoginPassword { get; set; }

    internal static void Drop(string token)
    {
        foreach (var tin in Session.Where(kv => kv.Value.Token == token).Select(kv => kv.Key).ToList()) Session.TryRemove(tin, out _);
    }

    /// <summary>Shu firmaning hali ishlayotgan sessiyasi (xotiradagi yoki saqlangan); yo'q bo'lsa null.</summary>
    async Task<string?> CachedAsync(string tin)
    {
        if (Session.TryGetValue(tin, out var live))
        {
            if (DateTime.UtcNow - live.Checked < Recheck) return live.Token;
            if (await ValidAsync(live.Token)) { Session[tin] = live with { Checked = DateTime.UtcNow }; return live.Token; }
            Session.TryRemove(tin, out _);
        }
        if (SavedSessions().TryGetValue(tin, out var saved) && saved.Token.Length > 0 && await ValidAsync(saved.Token))
        {
            Session[tin] = new Live(saved.Token, DateTime.UtcNow);
            return saved.Token;
        }
        return null;
    }

    /// <summary>
    /// Firma uchun yaroqli token: shu firmaning saqlangan sessiyasi (xotiradagi yoki Ishonch saqlagani);
    /// hech biri ishlamasa — ERI kalit bilan kirish (E-IMZO parol oynasi chiqadi).
    /// </summary>
    public async Task<string> TokenAsync(Firm firm, Action<string> status, EImzoCert? pick = null, bool passwordOnly = false)
    {
        if (await CachedAsync(firm.Tin) is { } ready) return ready;
        // 1) Didox login/paroli (login — firma STIRi): Sozlamalarda yoki Didox bo'limida bir marta saqlangan bo'lsa shu bilan kiriladi
        string? pwError = null;
        if (passwordOnly && (pick is not null || LoginPassword?.Invoke(firm.Tin) is not { Length: > 0 }))
            throw new InvalidOperationException($"{firm.Name} ({firm.Tin}): Didox paroli saqlanmagan — «+ Firma qo'shish» yoki Excel orqali firmani login paroli bilan kiriting.");
        if (pick is null && LoginPassword?.Invoke(firm.Tin) is { Length: > 0 } pw)
        {
            status("Didox'ga login va parol bilan kirilmoqda…");
            var (pc, pb) = await PostAsync($"/v1/auth/{firm.Tin}/password/uz", new { password = pw });
            if (pc is >= 200 and < 300 && TokenOf(pb) is { } pt)
            {
                Log.Write($"Didox: {firm.Tin} ga login/parol bilan kirildi");
                SaveSession(firm.Tin, pt, null);
                Session[firm.Tin] = new Live(pt, DateTime.UtcNow);
                return pt;
            }
            Log.Write($"Didox login/parol: {firm.Tin}, HTTP {pc}: {Short(pb)}");
            pwError = pc is 400 or 401 or 403 or 404 or 422 or 423
                ? $"{firm.Name} ({firm.Tin}): Didox login/paroli qabul qilinmadi (HTTP {pc}{(Short(pb) is { Length: > 0 } t ? ": " + t : "")}) — parolni tekshiring"
                : LoginError(pc, pb, $"{firm.Name} ({firm.Tin})");
        }
        await LoginGate.WaitAsync();
        try
        {
            // Navbat kutilayotganda boshqa so'rov shu firmaga kirib bo'lgan bo'lishi mumkin
            if (await CachedAsync(firm.Tin) is { } again) return again;
            if (passwordOnly && pwError is not null) throw new InvalidOperationException(pwError);   // faqat login/parol — ERI kalit so'ralmaydi
            // 2) ERI kalit (E-IMZO)
            string token, serial;
            try { (token, serial) = await EImzoLoginAsync(firm, status, pick); }
            catch (InvalidOperationException) when (pwError is not null) { throw new InvalidOperationException(pwError); }
            SaveSession(firm.Tin, token, serial);
            Session[firm.Tin] = new Live(token, DateTime.UtcNow);
            return token;
        }
        finally { LoginGate.Release(); }
    }

    // ---- ERI kalit (E-IMZO) bilan kirish ---------------------------------------------------------------

    /// <summary>
    /// Firma uchun kalitni o'zi tanlaydi: avval shu firma uchun oldin tanlangan kalit (hali amalda bo'lsa), keyin
    /// STIRi firma STIRiga teng yagona kalit. Topilmasa yoki bir nechta bo'lsa — null (foydalanuvchi ro'yxatdan tanlaydi).
    /// Muddati o'tgan kalitlar hisobga olinmaydi.
    /// </summary>
    public static EImzoCert? ChooseKey(string firmTin, IEnumerable<EImzoCert> certs, DateTime now, string? rememberedSerial = null)
    {
        var live = certs.Where(c => !c.IsExpired(now)).ToList();
        if (rememberedSerial is { Length: > 0 } && live.FirstOrDefault(c => c.Serial == rememberedSerial) is { } remembered) return remembered;
        var own = live.Where(c => c.OrgTin == firmTin).ToList();
        return own.Count == 1 ? own[0] : null;
    }

    /// <summary>Tanlash oynasi uchun tartib: shu firmaning kalitlari, keyin amaldagilari (nom bo'yicha), oxirida muddati o'tganlari.</summary>
    public static List<EImzoCert> OrderForPicker(string firmTin, IEnumerable<EImzoCert> certs, DateTime now) =>
        certs.OrderByDescending(c => c.OrgTin == firmTin && !c.IsExpired(now))
            .ThenBy(c => c.IsExpired(now))
            .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

    async Task<(string token, string serial)> EImzoLoginAsync(Firm firm, Action<string> status, EImzoCert? pick = null)
    {
        if (pick is not null) return await LoginWithAsync(firm, pick, false, status);
        status("E-IMZO kalitlari o'qilmoqda…");
        List<EImzoCert> certs;
        try { certs = await EImzoClient.ListAsync(); }
        catch (EImzoException e) { throw new InvalidOperationException(e.Message, e); }
        if (certs.Count == 0)
            throw new InvalidOperationException("E-IMZO'da birorta ham ERI kalit topilmadi — firma kaliti (.pfx) C:\\DSKEYS papkasida yoki ulangan fleshkada bo'lishi kerak.");
        var remembered = SavedSessions().TryGetValue(firm.Tin, out var saved) ? saved.Key : null;
        // O'tgan safar o'zi tanlangan kalitning parol oynasi yopilgan bo'lsa — bu safar ro'yxat ko'rsatiladi (boshqa kalit tanlash uchun)
        var cert = AskNext.Remove(firm.Tin) && certs.Count > 1 ? null : ChooseKey(firm.Tin, certs, DateTime.Now, remembered);
        var auto = cert is not null;
        if (cert is null)
        {
            // Faqat shu firmaning kalitlari (va oldin shu firma uchun tanlangani) — boshqa firmalarning kalitlari taklif qilinmaydi
            var mine = certs.Where(c => !c.IsExpired(DateTime.Now) && (c.OrgTin == firm.Tin || (remembered is { Length: > 0 } && c.Serial == remembered))).ToList();
            if (mine.Count == 0)
            {
                Log.Write($"Didox ERI: {firm.Tin} uchun kalit yo'q (jami {certs.Count} ta kalit, birortasi bu firmaniki emas)");
                var expired = certs.Any(c => c.OrgTin == firm.Tin);
                throw new InvalidOperationException(expired
                    ? $@"{firm.Name} ({firm.Tin}) ning ERI kaliti muddati o'tgan — yangi kalitni C:\DSKEYS papkasiga qo'ying."
                    : $@"{firm.Name} ({firm.Tin}) ning ERI kaliti yo'q — kalitni (.pfx) C:\DSKEYS papkasiga qo'ying yoki fleshkani ulang.");
            }
            status($"{firm.Name} ({firm.Tin}) uchun ERI kalitni tanlang…");
            Log.Write($"Didox ERI: {firm.Tin} uchun {mine.Count} ta kalit — ro'yxat ko'rsatildi");
            cert = KeyPicker is null ? null : await KeyPicker(firm, OrderForPicker(firm.Tin, mine, DateTime.Now));
            if (cert is null) throw new DidoxLoginCancelledException("ERI kalit tanlanmadi.");
        }
        return await LoginWithAsync(firm, cert, auto, status);
    }

    async Task<(string token, string serial)> LoginWithAsync(Firm firm, EImzoCert cert, bool auto, Action<string> status)
    {
        // Firmaning o'z kaliti — firma STIRi bilan kiriladi; boshqa kalit (rahbar/buxgalterning shaxsiy kaliti) — avval
        // egasi sifatida, keyin shu firma kabinetiga o'tiladi (Didox'da unga ruxsat berilgan bo'lishi kerak)
        var own = cert.OrgTin == firm.Tin;
        var loginId = own ? firm.Tin : cert.PersonId.Length > 0 ? cert.PersonId : cert.OrgTin;
        if (loginId.Length == 0) throw new InvalidOperationException($"«{cert.Title}» kalitida STIR ham, JShShIR ham yo'q — boshqa kalitni tanlang.");
        status($"E-IMZO oynasida «{cert.Title}» kaliti parolini kiriting…");
        EImzoSignature sig;
        try { sig = await EImzoClient.SignAsync(cert, loginId); }
        catch (EImzoException e) when (e.Cancelled)
        {
            if (auto) AskNext.Add(firm.Tin);
            throw new DidoxLoginCancelledException("ERI kalit paroli kiritilmadi (E-IMZO oynasi yopildi).", e);
        }
        catch (EImzoException e) { throw new InvalidOperationException(e.Message, e); }
        status("Didox'ga ERI kalit bilan kirilmoqda…");
        var signature = await TimestampAsync(sig);
        var (code, body) = await PostAsync($"/v1/auth/{loginId}/token/uz", new { signature });
        if (code is < 200 or >= 300)
        {
            Log.Write($"Didox ERI kirish: {loginId.Length} xonali ID, HTTP {code}: {Short(body)}");
            ForgetKey(firm.Tin); // shu kalit bilan kirib bo'lmadi — keyingi safar eslab qolingani ishlatilmaydi
            throw new InvalidOperationException(LoginError(code, body, own ? $"{firm.Name} ({firm.Tin})" : $"«{cert.Title}» kaliti egasi"));
        }
        var token = TokenOf(body) ?? throw new InvalidOperationException("Didox javobida token yo'q.");
        if (!own)
        {
            (code, body) = await PostAsync($"/v1/auth/company/{firm.Tin}/login/uz", new { signature }, token);
            if (code is < 200 or >= 300)
            {
                Log.Write($"Didox ERI: {firm.Tin} kabinetiga o'tish HTTP {code}: {Short(body)}");
                ForgetKey(firm.Tin);
                throw new InvalidOperationException($"«{cert.Title}» kaliti bilan {firm.Name} ({firm.Tin}) Didox kabinetiga kirib bo'lmadi (HTTP {code}) — " +
                    "bu kalit egasiga shu firmada ruxsat berilmagan. Firmaning o'z kalitini tanlang.");
            }
            token = TokenOf(body) ?? token; // Didox shu sessiyani firma kabinetiga o'tkazadi (token o'zgarmasligi mumkin)
        }
        Log.Write($"Didox ERI: {firm.Tin} ga kirildi ({(own ? "firma kaliti" : "boshqa kalit orqali")}, kalit …{cert.Serial[^Math.Min(4, cert.Serial.Length)..]})");
        return (token, cert.Serial);
    }

    /// <summary>
    /// Imzoga vaqt tamg'asi (timestamp) qo'shadi — Didox kirishda shuni talab qiladi. Odatda Didox tamg'ani imzoga
    /// o'zi biriktirib qaytaradi; biriktirmagan bo'lsa E-IMZO biriktiradi.
    /// </summary>
    static async Task<string> TimestampAsync(EImzoSignature sig)
    {
        var (code, body) = await PostAsync("/v1/dsvs/timestamp", new { pkcs7 = sig.Pkcs7, signatureHex = sig.SignatureHex });
        JsonNode? j = null;
        try { j = JsonNode.Parse(body); } catch { /* JSON emas */ }
        var stamp = Str(j?["timeStampTokenB64"]);
        if (code is < 200 or >= 300 || j?["success"]?.GetValue<bool>() != true || stamp.Length == 0)
        {
            Log.Write($"Didox vaqt tamg'asi: HTTP {code}: {Short(body)}");
            throw new InvalidOperationException($"Didox imzoga vaqt tamg'asi qo'ymadi (HTTP {code}{(Str(j?["reason"]) is { Length: > 0 } r ? ": " + r : "")}).");
        }
        if (j?["isAttachedPkcs7"]?.GetValue<bool>() == true) return stamp;
        try { return await EImzoClient.AttachTimestampAsync(sig, stamp); }
        catch (EImzoException e) { throw new InvalidOperationException(e.Message, e); }
    }

    static async Task<(int code, string body)> PostAsync(string path, object body, string? userKey = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Api + path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        if (userKey is not null) req.Headers.Add("user-key", userKey);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.AcceptLanguage.ParseAdd("uz");
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0");
        using var resp = await Http.SendAsync(req);
        return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync());
    }

    static string? TokenOf(string body)
    {
        try
        {
            var j = JsonNode.Parse(body);
            var token = Str(j?["token"]) is { Length: > 0 } a ? a : Str(j?["data"]?["token"]) is { Length: > 0 } b ? b : Str(j?["user"]?["token"]);
            return token.Length > 0 ? token : null;
        }
        catch { return null; }
    }

    /// <summary>Jurnal uchun: javobning boshi (token bo'lishi mumkin bo'lgan uzun satrlarsiz).</summary>
    static string Short(string body)
    {
        var s = Regex.Replace(body ?? "", @"[A-Za-z0-9+/=_\-]{40,}", "…");
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 200 ? s[..200] + "…" : s;
    }

    /// <summary>Didox kirish xatosini tushunarli matnga aylantiradi.</summary>
    public static string LoginError(int code, string body, string who)
    {
        var text = Short(body);
        if (text.Contains("not registered", StringComparison.OrdinalIgnoreCase))
            return $"{who} Didox'da ro'yxatdan o'tmagan — Didox'da shu kalit bilan bir marta ro'yxatdan o'tish kerak.";
        if (code == 423) return "Didox kirishni vaqtincha bloklagan (423) — keyinroq urinib ko'ring.";
        if (code == 429) return "Didox'ga so'rovlar juda ko'p (429) — bir daqiqadan keyin urinib ko'ring.";
        if (code >= 500) return $"Didox serveri javob bermayapti (HTTP {code}) — keyinroq urinib ko'ring.";
        return $"{who} Didox'iga ERI kalit bilan kirib bo'lmadi (HTTP {code}{(text.Length > 0 ? ": " + text : "")}).";
    }

    // ---- so'rovlar ----------------------------------------------------------------------------

    static Task<HttpResponseMessage> SendAsync(string token, string path, string accept = "application/json")
    {
        var req = new HttpRequestMessage(HttpMethod.Get, Api + path);
        req.Headers.Add("user-key", token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        if (accept != "application/json") req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.8));
        req.Headers.AcceptLanguage.ParseAdd("uz");
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0");
        return Http.SendAsync(req);
    }

    static async Task<JsonNode?> GetJsonAsync(string token, string path)
    {
        for (var a = 0; ; a++)
        {
            using var r = await SendAsync(token, path);
            if (r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                Drop(token); // keyingi bosishda shu firmaga qayta kiriladi
                throw new InvalidOperationException("Didox sessiyasi eskirgan — tugmani qayta bosing.");
            }
            if (((int)r.StatusCode == 429 || (int)r.StatusCode >= 500) && a < 3) { await Task.Delay(1500 * (a + 1)); continue; }
            if (!r.IsSuccessStatusCode) throw new InvalidOperationException($"Didox xatosi (HTTP {(int)r.StatusCode}).");
            return JsonNode.Parse(await r.Content.ReadAsStringAsync());
        }
    }

    public static string StatusName(int st) =>
        Signed.Contains(st) ? "Imzolangan" : Rejected.Contains(st) ? "Rad etilgan" : Deleted.Contains(st) ? "O'chirilgan"
        : st is 0 or 1 ? "Qoralama" : "Imzo kutilmoqda";

    /// <summary>Firma bilan hamkor o'rtasidagi barcha shartnomalar (rad etilgan, o'chirilgan va yuborilmagan qoralamalarsiz), eng yangisi birinchi.</summary>
    public async Task<List<JsonObject>> CandidatesAsync(string token, string partnerTin)
    {
        var items = new List<JsonObject>();
        // 007 — shartnoma shakli; 000 — erkin shakldagi hujjat (shartnoma PDF bo'lib yuklangan bo'lishi mumkin)
        foreach (var doctype in new[] { "007", "000" })
            foreach (var owner in new[] { 0, 1 })
            {
                var j = await GetJsonAsync(token, $"/v2/documents?page=1&limit=100&owner={owner}&doctype={doctype}&partner={partnerTin}");
                foreach (var x in (j?["data"] as JsonArray ?? new()).OfType<JsonObject>())
                    if (Str(x["partnerTin"]) == partnerTin && Str(x["doctype"]) == doctype && (doctype == "007" || IsContractLike(x)))
                        items.Add(x);
            }
        return items.Where(x =>
            {
                var st = Int(x["doc_status"]);
                return !Rejected.Contains(st) && !Deleted.Contains(st) && st is not (0 or 1);
            })
            .GroupBy(x => Str(x["doc_id"])).Select(g => g.First())
            // Bir xil hujjatning ikki nusxasi (kiruvchi va chiquvchi tomondan) bitta bo'lib ko'rinsin
            .GroupBy(x => Str(x["doctype"]) + "|" + Describe(x).number + "|" + ItemDate(x)).Select(g => g.OrderByDescending(x => Signed.Contains(Int(x["doc_status"]))).First())
            .OrderByDescending(ItemDate)
            .ThenByDescending(x => Str(x["created"]))
            .ToList();
    }

    /// <summary>
    /// Didox ID bo'yicha bitta hujjat (ro'yxat qatori ko'rinishida). Avval hamkor bilan hujjatlar ro'yxatidan qidiriladi
    /// (holati qanday bo'lmasin); u yerda bo'lmasa hujjatning o'zi so'raladi. Topilmasa null.
    /// </summary>
    public async Task<JsonObject?> ByIdAsync(string token, string docId, string partnerTin)
    {
        bool Same(JsonNode? n) => string.Equals(Str(n), docId, StringComparison.OrdinalIgnoreCase);
        foreach (var doctype in new[] { "007", "000" })
            foreach (var owner in new[] { 0, 1 })
            {
                var j = await GetJsonAsync(token, $"/v2/documents?page=1&limit=100&owner={owner}&doctype={doctype}&partner={partnerTin}");
                var hit = (j?["data"] as JsonArray ?? new()).OfType<JsonObject>().FirstOrDefault(x => Same(x["doc_id"]));
                if (hit is not null) return hit;
            }
        // Ro'yxatda yo'q (100 tadan ko'p hujjat yoki boshqa tur): hujjatning o'zi — kiruvchi, keyin chiquvchi tomondan
        foreach (var owner in new[] { 1, 0 })
        {
            try
            {
                var data = (await GetJsonAsync(token, $"/v1/documents/{Uri.EscapeDataString(docId)}?owner={owner}"))?["data"];
                if (data?["json"] is not JsonObject js) continue;
                var doc = data["document"];
                var type = Str(doc?["doctype"]) is { Length: > 0 } t ? t : js["contractdoc"] is not null && js["clients"] is not null ? "007" : "000";
                var status = Str(doc?["doc_status"]) is { Length: > 0 } s ? s : Str(data["doc_status"]);
                return new JsonObject
                {
                    ["doc_id"] = docId, ["owner"] = owner, ["doctype"] = type, ["doc_status"] = status,
                    ["name"] = Str(doc?["name"]), ["doc_date"] = Str(doc?["doc_date"]), ["partnerTin"] = partnerTin,
                    ["partnerCompany"] = Str(doc?["partnerCompany"]),
                };
            }
            catch (InvalidOperationException e) when (!e.Message.Contains("sessiyasi")) { /* bu tomondan yo'q */ }
        }
        return null;
    }

    static string ItemDate(JsonObject x) =>
        Str(x["contract_date"]) is { Length: > 0 } d ? d[..Math.Min(10, d.Length)] : Str(x["doc_date"]);

    /// <summary>Ro'yxatdagi qator uchun qisqa tavsif: raqam, sana (kk.oo.yyyy), holat, hujjat turi.</summary>
    public static (string number, string date, string status, string type) Describe(JsonObject x)
    {
        var number = Str(x["contract_number"]).Trim() is { Length: > 0 } n ? n : Str(x["name"]).Trim();
        var iso = ItemDate(x);
        var date = DateTime.TryParseExact(iso.Length >= 10 ? iso[..10] : iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            ? dt.ToString("dd.MM.yyyy") : iso;
        return (number, date, StatusName(Int(x["doc_status"])), Str(x["doctype"]) == "000" ? "erkin shakl" : "shartnoma");
    }

    static readonly Regex ContractWord = new(@"договор|шартнома|shartnoma|contract|келишув|kelishuv", RegexOptions.IgnoreCase);

    /// <summary>Erkin shakldagi hujjat shartnomami: shartnoma raqami berilgan yoki nomida «договор/шартнома».</summary>
    static bool IsContractLike(JsonObject x) => Str(x["contract_number"]).Trim().Length > 0 || ContractWord.IsMatch(Str(x["name"]));

    public async Task<DidoxContract> DetailsAsync(string token, JsonObject item, string partnerTin)
    {
        var id = Str(item["doc_id"]);
        var owner = Int(item["owner"]);
        var j = await GetJsonAsync(token, $"/v1/documents/{id}?owner={owner}");
        var js = j?["data"]?["json"] ?? throw new InvalidOperationException("Shartnoma ichi o'qilmadi.");
        if (Str(item["doctype"]) == "000") return await FreeFormAsync(token, item, js, partnerTin);
        var c = js["contractdoc"];
        var sides = new List<JsonNode?> { js["owner"] };
        sides.AddRange((js["clients"] as JsonArray ?? new()));
        var partner = sides.FirstOrDefault(s => Str(s?["tin"]) == partnerTin) ?? js["owner"];
        var firm = sides.FirstOrDefault(s => s is not null && Str(s["tin"]) != partnerTin);
        var number = Str(c?["contractno"]).Trim();
        var names = new List<string>();
        foreach (var p in (js["products"] as JsonArray ?? new()))
        {
            var n = Str(p?["name"]).Trim();
            if (n.Length > 0 && !names.Contains(n)) names.Add(n);
        }
        // Summa — shartnomada YOZILGAN summa (tovar qatoridagi narx emas); yo'q bo'lsa 1 mlrd va eslatma
        var (sum, sumNote) = ContractTerms.SumOrDefault(ContractTerms.StatedSum(js));
        // Maqsad — shu shartnomadagi eng oxirgi faktura tovarlaridan
        var inv = await InvoiceForAsync(token, partnerTin, number);
        var purpose = inv.Purpose.Length > 0 ? inv.Purpose : names.Count > 0 ? string.Join("; ", names) : Str(c?["contractname"]);
        return new DidoxContract(
            id, number, Str(c?["contractdate"]), Str(c?["contractexpiredate"]),
            StatusName(Int(item["doc_status"])),
            Str(partner?["name"]).Trim(), Str(partner?["tin"]),
            Str(partner?["account"]) is { Length: > 0 } a ? a : inv.Account,
            Str(partner?["bankid"]) is { Length: > 0 } b ? b : inv.Mfo,
            Str(firm?["account"]), sum, purpose, Join(sumNote, inv.Note), sumNote.Length > 0, Str(firm?["bankid"]) is { Length: > 0 } fm ? fm : inv.FirmMfo,
            ContractText(js), inv.Goods,
            Sender: Party(js["owner"]), Receiver: Party((js["clients"] as JsonArray)?.FirstOrDefault()));
    }

    /// <summary>Didox hujjatidagi tomon (owner/clients yoki seller/buyer) rekvizitlari.</summary>
    static DidoxParty? Party(JsonNode? s, string? tin = null) => s is null ? null : new DidoxParty(
        Str(s["name"]).Trim(), tin ?? Str(s["tin"]), Str(s["address"]).Trim(), Str(s["account"]), Str(s["bankid"]),
        Str(s["fio"]).Trim(), Str(s["mobile"]) is { Length: > 0 } m ? m : Str(s["workphone"]));

    static string Join(params string[] notes) => string.Join("; ", notes.Where(n => n.Length > 0));

    /// <summary>
    /// Erkin shakldagi hujjat: raqam, sana va hamkor nomi hujjatdan; hisob raqam va MFO unda yo'q — shu hamkorning
    /// eng oxirgi fakturasidagi sotuvchi/xaridor rekvizitlaridan olinadi. Summa va muddat bo'sh qoladi.
    /// </summary>
    async Task<DidoxContract> FreeFormAsync(string token, JsonObject item, JsonNode js, string partnerTin)
    {
        var c = js["contractdoc"];
        var d = js["document"];
        var partnerSide = Str(js["sellertin"]) == partnerTin ? js["seller"] : Str(js["buyertin"]) == partnerTin ? js["buyer"] : null;
        var name = Str(partnerSide?["name"]) is { Length: > 0 } n ? n : Str(item["partnerCompany"]);
        var number = Str(c?["contractno"]) is { Length: > 0 } cn ? cn : Str(d?["documentno"]) is { Length: > 0 } dn ? dn : Str(item["name"]);
        var date = Str(c?["contractdate"]) is { Length: > 0 } cd ? cd : Str(d?["documentdate"]) is { Length: > 0 } dd ? dd : Str(item["doc_date"]);
        var inv = await InvoiceForAsync(token, partnerTin, number);
        var (sum, sumNote) = ContractTerms.SumOrDefault(ContractTerms.StatedSum(js));
        return new DidoxContract(Str(item["doc_id"]), number.Trim(), date.Length >= 10 ? date[..10] : date, "",
            StatusName(Int(item["doc_status"])) + ", erkin shakl", name.Trim(), partnerTin, inv.Account, inv.Mfo, "", sum,
            inv.Purpose.Length > 0 ? inv.Purpose : Str(d?["documentname"]).Trim(), Join(sumNote, inv.Note), sumNote.Length > 0, inv.FirmMfo,
            "", inv.Goods,
            Sender: Party(js["seller"], Str(js["sellertin"])), Receiver: Party(js["buyer"], Str(js["buyertin"])));
    }

    public sealed record InvoiceInfo(string Account, string Mfo, string Purpose, string Note, string FirmAccount = "", string FirmMfo = "", string Goods = "");

    /// <summary>007 shartnoma JSON idan matn (Gemini uchun): nomi, bandlari va tovarlari.</summary>
    static string ContractText(JsonNode js)
    {
        var sb = new StringBuilder();
        sb.AppendLine(Str(js["contractdoc"]?["contractname"]));
        foreach (var p in (js["parts"] as JsonArray ?? new())) sb.AppendLine(Str(p?["title"])).AppendLine(Str(p?["body"]));
        foreach (var p in (js["products"] as JsonArray ?? new())) sb.AppendLine("Tovar: " + Str(p?["name"]) + " (" + Str(p?["catalogname"]) + ")");
        return sb.ToString();
    }

    /// <summary>
    /// Shu shartnoma raqamidagi eng oxirgi faktura (bo'lmasa hamkor bilan eng oxirgi faktura): hamkorning hisob raqami,
    /// MFO si va tovarlaridan shartnoma maqsadi (ContractTerms qoidalari).
    /// </summary>
    async Task<InvoiceInfo> InvoiceForAsync(string token, string partnerTin, string contractNo)
    {
        var list = await InvoiceItemsAsync(token, partnerTin);
        var refs = list.Select(x => new InvoiceRef(Str(x["doc_id"]), Int(x["owner"]), Str(x["contract_number"]), Str(x["doc_date"]), Str(x["created"]))).ToList();
        var hit = ContractTerms.LatestFor(refs, contractNo);
        var note = "";
        if (hit is null)
        {
            hit = refs.OrderByDescending(r => r.Date).ThenByDescending(r => r.Created, StringComparer.Ordinal).FirstOrDefault();
            if (hit is null) return new InvoiceInfo("", "", "", "hamkor bilan faktura topilmadi, maqsadni tekshiring");
            note = "bu shartnoma bo'yicha faktura yo'q, maqsad hamkorning oxirgi fakturasidan";
        }
        try
        {
            var j = await GetJsonAsync(token, $"/v1/documents/{hit.DocId}?owner={hit.Owner}");
            var js = j?["data"]?["json"];
            var side = Str(js?["sellertin"]) == partnerTin ? js?["seller"] : Str(js?["buyertin"]) == partnerTin ? js?["buyer"] : null;
            var own = Str(js?["sellertin"]) == partnerTin ? js?["buyer"] : js?["seller"];
            var mfo = Str(side?["bankid"]) is { Length: > 0 } b ? b : Str(side?["mfo"]);
            return new InvoiceInfo(Str(side?["account"]), mfo, ContractTerms.PurposeFrom(ContractTerms.InvoiceLines(js)), note,
                Str(own?["account"]), Str(own?["bankid"]) is { Length: > 0 } ob ? ob : Str(own?["mfo"]),
                string.Join("\n", ContractTerms.InvoiceLines(js).Select(l => l.Name + (l.CatalogName.Length > 0 ? " (" + l.CatalogName + ")" : "")).Distinct().Take(40)));
        }
        catch (Exception e)
        {
            Log.Error("Didox faktura", e);
            return new InvoiceInfo("", "", "", "faktura o'qilmadi, maqsadni tekshiring");
        }
    }

    /// <summary>Hamkor bilan fakturalar ro'yxati (kiruvchi va chiquvchi; rad etilgan va o'chirilganlarsiz).</summary>
    async Task<List<JsonObject>> InvoiceItemsAsync(string token, string partnerTin)
    {
        var list = new List<JsonObject>();
        foreach (var doctype in new[] { "002", "001" })
            foreach (var owner in new[] { 0, 1 })
            {
                try
                {
                    var j = await GetJsonAsync(token, $"/v2/documents?page=1&limit=50&owner={owner}&doctype={doctype}&partner={partnerTin}");
                    list.AddRange((j?["data"] as JsonArray ?? new()).OfType<JsonObject>()
                        .Where(x => Str(x["partnerTin"]) == partnerTin && !Rejected.Contains(Int(x["doc_status"])) && !Deleted.Contains(Int(x["doc_status"]))));
                }
                catch (Exception e) { Log.Error("Didox faktura ro'yxati", e); }
            }
        return list;
    }

    /// <summary>
    /// Hujjatning Didox'dagi PDF i — AYNAN o'zi, bayti-baytiga (hech narsa o'zgartirilmaydi, Didox'ga hech narsa yozilmaydi:
    /// faqat o'qish so'rovlari). Skanerlangan (rasm) hujjat ham shunday olinadi — matni keyin OCR bilan o'qiladi.
    /// Bir manzil bermasa keyingisi sinaladi; nima uchun olinmagani jurnalga yoziladi.
    /// </summary>
    public async Task<byte[]?> PdfAsync(string token, string docId)
    {
        var id = Uri.EscapeDataString(docId);
        foreach (var (kind, path) in new[] { ("view", $"/v1/documents/view/{id}/pdf/uz"), ("pdf", $"/v1/documents/{id}/pdf/uz"), ("file", $"/v1/documents/{id}/file/true/uz") })
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var r = await SendAsync(token, path, kind == "file" ? "application/json" : "application/pdf");
                    var bytes = await r.Content.ReadAsByteArrayAsync();
                    var code = (int)r.StatusCode;
                    if (r.IsSuccessStatusCode && ExtractPdf(bytes) is { } pdf) return pdf;
                    Log.Write($"Didox PDF {docId} [{kind}]: HTTP {code}, {r.Content.Headers.ContentType?.MediaType ?? "tur yo'q"}, {bytes.Length} bayt{(bytes.Length > 0 ? ", boshi: " + Head(bytes) : "")}");
                    if (code == 429 || code >= 500) { await Task.Delay(1500 * (attempt + 1)); continue; }
                    break;
                }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
                {
                    Log.Write($"Didox PDF {docId} [{kind}]: {e.GetType().Name}: {e.Message}");
                    await Task.Delay(1000 * (attempt + 1));
                }
            }
        return null;
    }

    /// <summary>
    /// Javobdan PDF: javobning o'zi PDF bo'lsa — o'sha baytlar (o'zgartirilmagan); JSON ichida base64 bo'lsa — ochilgani.
    /// PDF bo'lmasa null.
    /// </summary>
    public static byte[]? ExtractPdf(byte[] bytes)
    {
        if (IsPdf(bytes)) return bytes;
        if (bytes.Length < 16 || bytes.Length > 80_000_000) return null;
        // JSON: {"data":"JVBERi0x…"} yoki ichma-ich — «%PDF-» ning base64 ko'rinishi «JVBERi0» bilan boshlanadi
        var text = Encoding.UTF8.GetString(bytes);
        var m = Regex.Match(text, @"JVBERi0[A-Za-z0-9+/=\\rn\s]{100,}");
        if (!m.Success) return null;
        try
        {
            var raw = Convert.FromBase64String(Regex.Replace(m.Value, @"\\[rn]|\s", "").TrimEnd('\\'));
            return IsPdf(raw) ? raw : null;
        }
        catch (FormatException) { return null; }
    }

    /// <summary>«%PDF-» belgisi fayl boshida (ba'zan oldida bir necha bayt bo'ladi) turibdimi.</summary>
    public static bool IsPdf(byte[] b)
    {
        var limit = Math.Min(b.Length - 5, 1024);
        for (var i = 0; i <= limit; i++)
            if (b[i] == '%' && b[i + 1] == 'P' && b[i + 2] == 'D' && b[i + 3] == 'F' && b[i + 4] == '-') return true;
        return false;
    }

    /// <summary>Jurnal uchun javobning birinchi belgilari (PDF bo'lmagan javob nima ekanini ko'rish uchun).</summary>
    static string Head(byte[] b)
    {
        var s = Encoding.UTF8.GetString(b, 0, Math.Min(b.Length, 240));
        // JSON dagi «Нет» ko'rinishida kodlangan harflar o'qiladigan qilib ochiladi
        s = Regex.Replace(s, @"\\u([0-9a-fA-F]{4})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
        s = Regex.Replace(new string(s.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray()), @"\s+", " ").Trim();
        return s.Length > 120 ? s[..120] + "…" : s;
    }

    // ---- yordamchilar ---------------------------------------------------------------------------

    static string Str(JsonNode? n)
    {
        if (n is null) return "";
        try { return n.GetValueKind() == JsonValueKind.String ? n.GetValue<string>() : n.ToJsonString().Trim('"'); }
        catch { return ""; }
    }

    static int Int(JsonNode? n) => int.TryParse(Str(n), out var v) ? v : -1;

    static decimal Dec(JsonNode? n) =>
        decimal.TryParse(Str(n).Replace(" ", "").Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : 0;
}
