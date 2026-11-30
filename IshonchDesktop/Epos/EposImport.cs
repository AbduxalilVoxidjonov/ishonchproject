using System.Globalization;
using IshonchDesktop.Models;

namespace IshonchDesktop.Epos;

/// <summary>
/// «Communicator'dan yuklash»: E-POS Communicator bazasidagi barcha cheklarni (1C integratsiyasi, Communicator oynasi va Ishonch
/// orqali sotilganlar, qaytarishlar bilan) FAQAT O'QIB «E-POS cheklari» jurnaliga qo'shadi. Fiskal modulga hech narsa yuborilmaydi.
/// Chek qaysi firmaga tegishli — terminal shu bazaga biriktirilgan fiskal modul bo'lsa (Sozlamalar → E-POS).
/// </summary>
public static class EposImport
{
    public sealed record Result(int Communicators, int Seen, int Added, int Updated, List<string> Errors);

    public static async Task<Result> RunAsync(IReadOnlyList<BaseEntry> bases, Action<string>? progress = null, CancellationToken ct = default)
    {
        var prefs = ZoomStore.Settings?.EposByBase ?? new Dictionary<string, EposPrefs>();
        var urls = prefs.Values.Select(p => p.Url).Append(UzposClient.DefaultUrl)
            .Where(u => u.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var known = EposJournal.All();
        bool Complete(string terminal, string seq) =>
            known.Any(r => r.TerminalId == terminal && r.ReceiptSeq == seq && !r.Legacy && r.Items.Count > 0);

        int communicators = 0, seen = 0, added = 0, updated = 0;
        var errors = new List<string>();
        foreach (var url in urls)
        {
            ct.ThrowIfCancellationRequested();
            using var client = new UzposClient(url);
            List<ChequeSummary> list;
            try { list = await client.ListChequesAsync(); }
            catch (Exception e) when (e is UzposException or IOException or HttpRequestException)
            {
                if (url != UzposClient.DefaultUrl || urls.Count == 1) errors.Add($"{url}: {e.Message}");
                continue;
            }
            communicators++;
            seen += list.Count;
            var fresh = list.Where(c => !Complete(c.TerminalId, c.ReceiptSeq)).ToList();
            var incoming = new List<EposReceipt>();
            for (var i = 0; i < fresh.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Invoke($"Communicator: {i + 1}/{fresh.Count} chek o'qilmoqda…");
                try { incoming.Add(FillFirm(ToReceipt(await client.GetChequeAsync(fresh[i].Id), bases, prefs), known)); }
                catch (Exception e) when (e is UzposException or IOException or HttpRequestException)
                {
                    errors.Add($"chek {fresh[i].TerminalId} № {fresh[i].ReceiptSeq}: {e.Message}");
                }
            }
            var (a, u) = EposJournal.Merge(incoming);
            added += a;
            updated += u;
        }
        Log.Write($"E-POS: Communicator dan yuklandi — {communicators} ta Communicator, {seen} ta chek, {added} ta yangi, {updated} ta yangilandi" +
                  (errors.Count > 0 ? $", {errors.Count} ta xato" : ""));
        return new Result(communicators, seen, added, updated, errors);
    }

    /// <summary>Firma aniqlanmagan bo'lsa — shu terminal bilan jurnalda avval yozilgan chekdagi firma.</summary>
    static EposReceipt FillFirm(EposReceipt r, List<EposReceipt> known)
    {
        if (r.Firm.Length > 0) return r;
        var same = known.FirstOrDefault(k => k.Firm.Length > 0 && k.TerminalId.Length > 0 && k.TerminalId == r.TerminalId);
        return same is null ? r : r with { Firm = same.Firm, Inn = same.Inn, Db = same.Db, ProfileKey = same.ProfileKey };
    }

    public static EposReceipt ToReceipt(CommunicatorCheque c, IReadOnlyList<BaseEntry> bases, IReadOnlyDictionary<string, EposPrefs> prefs)
    {
        // Terminal → shu fiskal modul biriktirilgan baza (EposPrefs.Module: «Terminal VG…, FactoryID …»)
        var key = prefs.FirstOrDefault(p => c.TerminalId.Length > 0 && p.Value.Module.Contains(c.TerminalId, StringComparison.OrdinalIgnoreCase)).Key;
        var b = key is null ? null : bases.FirstOrDefault(x => x.ProfileKey == key);
        var time = DateTime.TryParseExact(c.DateTime, "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : DateTime.Now;
        var refund = !string.Equals(c.Type, "sale", StringComparison.OrdinalIgnoreCase);
        return new EposReceipt
        {
            Kind = refund ? "refund" : "sale", Time = time, Firm = b?.Firm ?? "", Inn = b?.Inn ?? "", Db = b?.Db ?? "", ProfileKey = b?.ProfileKey ?? "",
            Module = c.TerminalId, TerminalId = c.TerminalId, ReceiptSeq = c.ReceiptSeq, FiscalSign = c.FiscalSign, DateTime = c.DateTime,
            QrUrl = c.QrUrl, CashTiyin = c.CashTiyin, CardTiyin = c.CardTiyin, ExternalId = c.ExternalId, Items = c.Items,
            RefundOf = refund ? c.ChequeFrom : null, Source = "communicator", CommunicatorId = c.Id,
        };
    }
}
