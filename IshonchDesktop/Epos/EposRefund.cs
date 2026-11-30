using IshonchDesktop.Models;

namespace IshonchDesktop.Epos;

/// <summary>
/// «E-POS cheklari» dagi «Qaytarish (vozvrat)»: jurnaldagi sotuv cheki aynan qanday yuborilgan bo'lsa, shu qatorlar bilan
/// qaytarish cheki yaratiladi. Faqat shu bazaga biriktirilgan fiskal modul ulangan bo'lsa; har qaytarishdan oldin aniq tasdiq
/// so'raladi; bir chek ikki marta qaytarilmaydi (jurnal belgisi va parallel yuborish to'sig'i).
/// </summary>
public static class EposRefund
{
    static readonly HashSet<string> InFlight = new();

    public static async Task<string> RunAsync(IWin32Window? owner, string id)
    {
        var r = EposJournal.Find(id) ?? throw new InvalidOperationException("Chek jurnalda topilmadi.");
        if (r.Kind != "sale") throw new InvalidOperationException("Bu qaytarish cheki — uni qaytarib bo'lmaydi.");
        if (r.RefundedBy is not null) throw new InvalidOperationException("Bu chek allaqachon qaytarilgan.");
        if (r.Legacy || r.Items.Count == 0)
            throw new InvalidOperationException("Bu eski yozuv — chek tovarlari saqlanmagan. Uni E-POS Communicator oynasining o'zida qaytaring.");

        var prefs = ZoomStore.Settings?.GetEpos(r.ProfileKey) ?? new EposPrefs();
        using var client = new UzposClient(prefs.Url);
        var module = await client.GetModuleNameAsync()
            ?? throw new InvalidOperationException("Fiskal modul aniqlanmadi — E-POS Communicator ishlayotganini tekshiring.");
        // Taqqoslash terminal raqami bo'yicha (Communicator dan yuklangan chekda modul nomi — faqat terminal)
        var sameModule = r.TerminalId.Length > 0 ? module.Contains(r.TerminalId, StringComparison.OrdinalIgnoreCase) : module == r.Module;
        if (r.Module.Length > 0 && !sameModule)
            throw new InvalidOperationException($"Chek «{r.Module}» fiskal modulida sotilgan, hozir esa «{module}» ulangan — qaytarish shu modulda bo'lishi kerak.");

        var total = r.TotalTiyin / 100m;
        var text = "Bu HAQIQIY QAYTARISH (vozvrat) cheki yaratadi va OFD ga yuboriladi.\n\n"
            + $"Firma: {r.Firm} ({r.Inn})\nBaza: {r.Db}\nAsl chek: № {r.ReceiptSeq}, fiskal belgi {r.FiscalSign}, {r.Time:dd.MM.yyyy HH:mm}\n"
            + $"Tovarlar: {r.Items.Count} qator\nQaytariladigan summa: {total:N2} so'm (karta)\n\nDavom etamizmi?";
        if (MessageBox.Show(owner, text, "Chekni qaytarish", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return "Qaytarish bekor qilindi.";

        lock (InFlight)
        {
            if (!InFlight.Add(id)) throw new InvalidOperationException("Bu chek hozir qaytarilmoqda — kuting.");
        }
        try
        {
            if (EposJournal.Find(id)?.RefundedBy is not null) throw new InvalidOperationException("Bu chek allaqachon qaytarilgan.");
            var original = new SaleResult(r.TerminalId, r.ReceiptSeq, r.FiscalSign, r.DateTime, r.QrUrl);
            var result = await client.RefundAsync(r.Items.Select(i => i.ToSaleItem()).ToList(), 0, r.TotalTiyin, original,
                "R-" + r.ExternalId, confirmRealFiscalReceipt: true);
            EposJournal.Add(new EposReceipt
            {
                Kind = "refund", Firm = r.Firm, Inn = r.Inn, Db = r.Db, ProfileKey = r.ProfileKey, Module = module,
                TerminalId = result.TerminalId, ReceiptSeq = result.ReceiptSeq, FiscalSign = result.FiscalSign, DateTime = result.DateTime,
                QrUrl = result.QrCodeUrl, CashTiyin = 0, CardTiyin = r.TotalTiyin, ExternalId = "R-" + r.ExternalId,
                Items = r.Items, RefundOf = r.Id,
            });
            Log.Write($"E-POS qaytarish: {r.Db} chek №{r.ReceiptSeq} → qaytarish №{result.ReceiptSeq}, FP {result.FiscalSign}");
            return $"Qaytarildi: qaytarish cheki № {result.ReceiptSeq}, fiskal belgi {result.FiscalSign}.";
        }
        catch (UzposException e) when (e.Definite)
        {
            throw new InvalidOperationException("Qaytarish cheki YARATILMADI — fiskal modul rad etdi: " + e.Message);
        }
        catch (Exception e) when (e is UzposException or IOException or HttpRequestException)
        {
            throw new InvalidOperationException("Qaytarish natijasi NOANIQ (javob kelmadi): " + e.Message + ". Communicator dagi so'nggi chekni tekshiring, qayta urinmang.");
        }
        finally { lock (InFlight) InFlight.Remove(id); }
    }
}
