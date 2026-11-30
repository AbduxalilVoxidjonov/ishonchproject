using System.Globalization;
using System.Text.Json;
using IshonchDesktop.Models;

namespace IshonchDesktop.Epos;

/// <summary>Chekning bitta qatori — fiskal modulga AYNAN yuborilgan ko'rinishda (summalar tiyinda, miqdor ×1000). Qaytarish shundan quriladi.</summary>
public sealed record EposItem(string Name, string ClassCode, string PackageCode, long PriceTiyin, long Amount, long VatTiyin, int VatPercent,
    string? Label, string? Barcode)
{
    public SaleItem ToSaleItem() => new(ClassCode, PackageCode, Name, PriceTiyin, Amount, VatTiyin, VatPercent, Label, Barcode);
    public static EposItem From(SaleItem i) => new(i.Name, i.ClassCode, i.PackageCode, i.PriceTiyin, i.Amount, i.VatTiyin, i.VatPercent, i.Label, i.Barcode);
}

/// <summary>
/// E-POS orqali yaratilgan fiskal chek (sotuv yoki qaytarish): qaysi firma/baza, qaysi fiskal modul, chek raqami, fiskal belgi,
/// tovarlar va summalar. <see cref="Legacy"/> — eski jurnaldan (uzpos-sales.log) tiklangan, tovarlari saqlanmagan yozuv.
/// </summary>
public sealed record EposReceipt
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    /// <summary>"sale" yoki "refund".</summary>
    public string Kind { get; init; } = "sale";
    public System.DateTime Time { get; init; } = System.DateTime.Now;
    public string Firm { get; init; } = "";
    public string Inn { get; init; } = "";
    public string Db { get; init; } = "";
    public string ProfileKey { get; init; } = "";
    public string Module { get; init; } = "";
    public string TerminalId { get; init; } = "";
    public string ReceiptSeq { get; init; } = "";
    public string FiscalSign { get; init; } = "";
    /// <summary>Fiskal modul qaytargan sana-vaqt matni (qaytarishda aynan shu kerak).</summary>
    public string DateTime { get; init; } = "";
    public string QrUrl { get; init; } = "";
    public long CashTiyin { get; init; }
    public long CardTiyin { get; init; }
    public string ExternalId { get; init; } = "";
    public List<EposItem> Items { get; init; } = [];
    /// <summary>Qaytarish chekida — qaytarilgan sotuv chekining Id si.</summary>
    public string? RefundOf { get; init; }
    /// <summary>Sotuv chekida — uni qaytargan chekning Id si.</summary>
    public string? RefundedBy { get; set; }
    public bool Legacy { get; init; }
    /// <summary>"ishonch" — dasturning o'zi sotgan; "communicator" — Communicator bazasidan yuklangan (1C, Communicator oynasi…).</summary>
    public string Source { get; init; } = "ishonch";
    /// <summary>Communicator bazasidagi chek identifikatori (yuklanganda yoki mos kelganda).</summary>
    public string? CommunicatorId { get; set; }
    /// <summary>Eski jurnaldan tiklangan yozuvda jami (tovarlar yo'q).</summary>
    public long LegacyTotalTiyin { get; init; }

    public long TotalTiyin => Items.Count > 0 ? Items.Sum(i => i.PriceTiyin) : LegacyTotalTiyin;
}

/// <summary>
/// Barcha bazalar bo'yicha E-POS cheklari jurnali (%APPDATA%\Ishonch\epos-receipts.json). Har sotuv va qaytarish shu yerga
/// yoziladi; birinchi o'qishda eski «uzpos-sales.log» dagi sotuvlar ham (tovarlarsiz) qo'shiladi.
/// </summary>
public static class EposJournal
{
    static readonly object Gate = new();
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };
    static List<EposReceipt>? items;

    public static string FilePath { get; set; } = Path.Combine(Paths.AppData, "epos-receipts.json");
    public static string LegacyLogPath { get; set; } = Path.Combine(Paths.AppData, "uzpos-sales.log");

    /// <summary>Jurnal o'zgarganda (istalgan oqimdan).</summary>
    public static event Action? Changed;

    static List<EposReceipt> Items()
    {
        if (items is not null) return items;
        try { items = File.Exists(FilePath) ? JsonSerializer.Deserialize<List<EposReceipt>>(File.ReadAllText(FilePath), Json) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { Log.Error("EposJournal", e); items = []; }
        // Eski jurnal: shu yerda yo'q fiskal belgilar qo'shiladi (bir marta — keyin jurnal faylida turadi)
        var known = items.Select(r => r.FiscalSign).Where(f => f.Length > 0).ToHashSet();
        var legacy = ParseLegacy(SafeRead(LegacyLogPath)).Where(r => !known.Contains(r.FiscalSign)).ToList();
        if (legacy.Count > 0) { items.AddRange(legacy); Save(); }
        return items;
    }

    static string SafeRead(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>«2026-11-30 10:01:28 baza=TestDB11 1C-chek=… chek=123 fp=456 jami=1500000» qatorlari (jami tiyinda).</summary>
    public static List<EposReceipt> ParseLegacy(string text)
    {
        var list = new List<EposReceipt>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length < 20 || !System.DateTime.TryParseExact(line[..19], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) continue;
            var f = line[20..].Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2)).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[1]);
            if (!f.TryGetValue("fp", out var fp) || fp.Length == 0) continue;
            list.Add(new EposReceipt
            {
                Id = "L" + fp, Time = t, Db = f.GetValueOrDefault("baza", ""), ReceiptSeq = f.GetValueOrDefault("chek", ""), FiscalSign = fp,
                ExternalId = f.GetValueOrDefault("1C-chek", ""), Legacy = true,
                LegacyTotalTiyin = long.TryParse(f.GetValueOrDefault("jami", ""), out var j) ? j : 0,
            });
        }
        return list;
    }

    public static List<EposReceipt> All()
    {
        lock (Gate) return Items().OrderByDescending(r => r.Time).ToList();
    }

    public static EposReceipt? Find(string id)
    {
        lock (Gate) return Items().FirstOrDefault(r => r.Id == id);
    }

    public static void Add(EposReceipt r)
    {
        lock (Gate)
        {
            var list = Items();
            list.Add(r);
            if (r.RefundOf is { } of && list.FirstOrDefault(x => x.Id == of) is { } original) original.RefundedBy = r.Id;
            Save();
        }
        Changed?.Invoke();
    }

    static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(items, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Error("EposJournal.Save", e); }
    }

    /// <summary>
    /// Communicator dan yuklash: hali jurnalda yo'q cheklar qo'shiladi; tovarlari yo'q (eski) yozuv shu chek bilan almashtiriladi.
    /// Mos kelish: fiskal belgi, bo'lmasa terminal + chek raqami. Qaytarishlar asl chekka bog'lanadi. Natija: (qo'shildi, yangilandi).
    /// </summary>
    public static (int Added, int Updated) Merge(IEnumerable<EposReceipt> incoming)
    {
        int added = 0, updated = 0;
        lock (Gate)
        {
            var list = Items();
            foreach (var r in incoming)
            {
                var i = list.FindIndex(x => (r.FiscalSign.Length > 0 && x.FiscalSign == r.FiscalSign)
                    || (x.TerminalId.Length > 0 && x.TerminalId == r.TerminalId && x.ReceiptSeq == r.ReceiptSeq));
                if (i < 0) { list.Add(r); added++; continue; }
                var old = list[i];
                if (old.Legacy || old.Items.Count == 0)
                {
                    // Eski yozuvdagi baza (uzpos-sales.log dan) yangi chekda firma aniqlanmagan bo'lsa saqlanadi
                    list[i] = r with
                    {
                        Id = old.Id, RefundedBy = old.RefundedBy ?? r.RefundedBy, Time = old.Legacy ? r.Time : old.Time,
                        Firm = r.Firm.Length > 0 ? r.Firm : old.Firm, Inn = r.Inn.Length > 0 ? r.Inn : old.Inn,
                        Db = r.Db.Length > 0 ? r.Db : old.Db, ProfileKey = r.ProfileKey.Length > 0 ? r.ProfileKey : old.ProfileKey,
                        Source = old.Source,
                    };
                    updated++;
                }
                else if (old.CommunicatorId is null && r.CommunicatorId is not null) old.CommunicatorId = r.CommunicatorId;
            }
            // Qaytarishlar: Communicator dagi asl chek identifikatori orqali bog'lanadi
            foreach (var r in list.Where(x => x.Kind == "refund" && x.RefundOf is { Length: > 0 }).ToList())
            {
                if (list.FirstOrDefault(x => x.Id == r.RefundOf) is { } byId) { byId.RefundedBy ??= r.Id; continue; }
                if (list.FirstOrDefault(x => x.CommunicatorId == r.RefundOf) is { } orig)
                {
                    var k = list.IndexOf(r);
                    list[k] = r with { RefundOf = orig.Id };
                    orig.RefundedBy ??= r.Id;
                }
            }
            if (added + updated > 0) Save();
        }
        if (added + updated > 0) Changed?.Invoke();
        return (added, updated);
    }

    /// <summary>Sinovlar uchun: xotiradagi nusxani tashlaydi (fayl qayta o'qiladi).</summary>
    public static void ResetForTests() { lock (Gate) items = null; }
}
