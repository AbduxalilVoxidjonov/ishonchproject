using System.Globalization;
using IshonchCore.OneC;
using IshonchCore.Office;
using IshonchCore.Reports;

namespace IshonchCore.Checks;

/// <summary>Tekshiruv darajasi: xato → ogohlantirish → ma'lumot uchun → joyida.</summary>
public static class CheckLevel
{
    public const string Error = "error";
    public const string Warn = "warn";
    public const string Info = "info";
    public const string Ok = "ok";

    public static int Rank(string level) => level switch { Error => 0, Warn => 1, Info => 2, _ => 3 };
}

/// <summary>Bitta tekshiruv natijasi: qisqa sarlavha, tushuntirish/maslahat va (ixtiyoriy) 10 qatorgacha jadval.</summary>
public sealed record CheckItem(string Key, string Level, string Title, string Detail,
    IReadOnlyList<string>? Columns = null, IReadOnlyList<IReadOnlyList<string>>? Rows = null);

/// <summary>Bitta baza bo'yicha tekshiruv.</summary>
/// <summary>Asosiy ko'rsatkichlar sanaga: kassa, bank, debitorlik, kreditorlik, to'lanmagan soliqlar (manfiy — ortiqcha to'langan).</summary>
public sealed record CheckKpis(decimal Cash, decimal Bank, decimal Receivables, decimal Payables, decimal Tax);

public sealed record CheckReport(DateOnly Date, string Source, string Chart, IReadOnlyList<CheckItem> Items, decimal MoneyBalance, CheckKpis? Kpis = null)
{
    public int Errors => Items.Count(i => i.Level == CheckLevel.Error);
    public int Warnings => Items.Count(i => i.Level == CheckLevel.Warn);
    /// <summary>Eng muhim muammo (jadval uchun) — xato bo'lmasa ogohlantirish.</summary>
    public string TopIssue => Items.FirstOrDefault(i => i.Level is CheckLevel.Error or CheckLevel.Warn)?.Title ?? "Joyida";
}

/// <summary>
/// Qoidalarga asoslangan raqamlar tekshiruvi (AI siz): ОСВ balansi, kassa/bankda kredit qoldiq, kunlik manfiy qoldiq,
/// tovar/materiallarda kredit qoldiq, qarzlar jamlanishi, hisobdor shaxslar, soliqlar. Faqat o'qiydi.
/// </summary>
public static class BaseChecks
{
    const int MaxRows = 10;

    public static async Task<CheckReport> RunAsync(AccountingReports reports, DateOnly date, CancellationToken ct = default)
    {
        var data = reports.Data;
        var plan = await reports.PlanAsync(ct);
        var month = new Period(new DateOnly(date.Year, date.Month, 1), date);
        var items = new List<CheckItem>();

        // Asosiy ma'lumot — olinmasa butun tekshiruv xato (ulanish/login muammosi)
        var accounts = (await data.TurnoversAsync(month, ct)).ToList();

        // 1. ОСВ balansi
        decimal recvTotal = 0, payTotal = 0;
        decimal cd = accounts.Sum(a => a.CloseDr), cc = accounts.Sum(a => a.CloseCr), td = accounts.Sum(a => a.TurnDr), tc = accounts.Sum(a => a.TurnCr);
        if (cd != cc || td != tc)
            items.Add(new("trial_unbalanced", CheckLevel.Error, "ОСВ balanslanmagan",
                $"Yakuniy qoldiq: Dt {M(cd)} / Kt {M(cc)} (farq {M(Math.Abs(cd - cc))}); aylanma: Dt {M(td)} / Kt {M(tc)}. " +
                "Odatda bir tomonlama provodka yoki buzilgan hujjat. 1C da «Итоги» ni qayta hisoblang va hujjatlarni tekshiring."));
        else
            items.Add(new("trial_ok", CheckLevel.Ok, "ОСВ balansda", $"Dt = Kt ({M(cd)})."));

        // 2. Kassa/bankda kredit qoldiq (pul manfiy)
        var moneyCredit = accounts.Where(a => ChartPlan.Matches(a.Code, plan.Money) && a.CloseCr > a.CloseDr).ToList();
        if (moneyCredit.Count > 0)
            items.Add(new("money_credit", CheckLevel.Error, $"Kassa/bankda manfiy qoldiq — {moneyCredit.Count} ta hisob",
                "Pul hisobida kredit qoldiq bo'lishi mumkin emas: chiqim kirimdan oldin kiritilgan yoki kirim yo'q.",
                ["Hisob", "Nomi", "Qoldiq"], moneyCredit.Take(MaxRows).Select(a => R(a.Code, a.Name, M(a.CloseDr - a.CloseCr))).ToList()));

        // 3. Tovar/materiallarda kredit qoldiq
        var goodsCredit = accounts.Where(a => ChartPlan.Matches(a.Code, plan.Goods) && a.CloseCr > a.CloseDr).ToList();
        if (goodsCredit.Count > 0)
            items.Add(new("goods_credit", CheckLevel.Warn, $"Tovar/materiallarda kredit qoldiq — {goodsCredit.Count} ta hisob",
                "Ombor hisobida kredit qoldiq — sotish/hisobdan chiqarish kirimdan oldin sanalangan yoki kirim hujjati yo'q.",
                ["Hisob", "Nomi", "Qoldiq"], goodsCredit.Take(MaxRows).Select(a => R(a.Code, a.Name, M(a.CloseDr - a.CloseCr))).ToList()));

        // 4. Shu oyda kun oxirida manfiy kassa/bank
        foreach (var (key, title, prefixes) in new[] { ("cash_days", "Kassa", plan.Cash), ("bank_days", "Bank", plan.Bank) })
        {
            try
            {
                var (opening, days) = await data.DailyAsync(month, prefixes, ct);
                var bal = opening;
                var negative = new List<IReadOnlyList<string>>();
                foreach (var d in days.OrderBy(d => d.Day))
                {
                    bal += d.In - d.Out;
                    if (bal < 0) negative.Add(R(d.Day.ToString("dd.MM.yyyy"), M(d.In), M(d.Out), M(bal)));
                }
                if (negative.Count > 0)
                    items.Add(new(key, CheckLevel.Error, $"{title}: {negative.Count} kunda kun oxiri qoldig'i manfiy",
                        "Hujjat sanalarini tekshiring (chiqim kirimdan oldin) yoki yetishmayotgan kirimni kiriting.",
                        ["Sana", "Kirim", "Chiqim", "Kun oxiri"], negative.Take(MaxRows).ToList()));
            }
            catch (ReportException e)
            {
                items.Add(new(key, CheckLevel.Info, $"{title} kunma-kun tekshirilmadi", e.Message));
            }
        }

        // 5. Qarzlar: jami va bitta kontragentda jamlanish
        try
        {
            var parties = (await data.PartyBalancesAsync(date, plan.Debts, ct))
                .GroupBy(b => b.Party).Select(g => (party: g.Key.Length == 0 ? "(kontragentsiz)" : g.Key, net: g.Sum(b => b.Dr - b.Cr)))
                .Where(p => p.net != 0).ToList();
            var debtors = parties.Where(p => p.net > 0).OrderByDescending(p => p.net).ToList();
            var creditors = parties.Where(p => p.net < 0).OrderBy(p => p.net).ToList();
            decimal recv = debtors.Sum(p => p.net), pay = -creditors.Sum(p => p.net);
            (recvTotal, payTotal) = (recv, pay);
            items.Add(new("debts_total", CheckLevel.Info, $"Debitorlik {M(recv)} · kreditorlik {M(pay)}",
                $"Bizga qarzdor: {debtors.Count} ta, biz qarzdormiz: {creditors.Count} ta kontragent.",
                ["Kontragent", "Bizga qarz"], debtors.Take(5).Select(p => R(p.party, M(p.net))).ToList()));
            if (debtors.Count >= 3 && recv > 0 && debtors[0].net / recv >= 0.5m)
                items.Add(new("debts_concentration", CheckLevel.Warn,
                    $"Debitorlikning {debtors[0].net / recv:P0} qismi bitta kontragentda",
                    $"{debtors[0].party}: {M(debtors[0].net)}. Akt sverka yuboring va to'lov muddatlarini tekshiring."));
            var noParty = parties.Where(p => p.party == "(kontragentsiz)").ToList();
            if (noParty.Count > 0)
                items.Add(new("debts_no_party", CheckLevel.Warn, "Hisob-kitob hisobida kontragentsiz qoldiq",
                    $"Qoldiq: {M(noParty.Sum(p => p.net))}. Provodkada subkonto (kontragent) to'ldirilmagan."));
        }
        catch (ReportException e)
        {
            // Kontragentlar bo'yicha qoldiq olinmasa (masalan «1C oynasi orqali») — jami ОСВ dagi hisob qoldiqlaridan
            // (hisob-kitob hisoblarida qoldiq kontragentlar bo'yicha yoyilgan: Dt — bizga qarz, Kt — biz qarzdormiz)
            var debtAccounts = accounts.Where(a => ChartPlan.Matches(a.Code, plan.Debts)).ToList();
            (recvTotal, payTotal) = (debtAccounts.Sum(a => a.CloseDr), debtAccounts.Sum(a => a.CloseCr));
            items.Add(new("debts_total", CheckLevel.Info, $"Debitorlik {M(recvTotal)} · kreditorlik {M(payTotal)} (ОСВ bo'yicha)",
                "Kontragentlar kesimida tekshirilmadi: " + e.Message));
        }

        // 6. Hisobdor shaxslar
        var accountable = accounts.Where(a => ChartPlan.Matches(a.Code, plan.Accountable)).Sum(a => a.CloseDr - a.CloseCr);
        if (accountable > 0)
            items.Add(new("accountable_open", CheckLevel.Info, $"Hisobdor shaxslarda {M(accountable)}",
                "Berilgan bo'naklar bo'yicha avans hisobotlari topshirilganini tekshiring."));

        // 7. Soliqlar
        var tax = accounts.Where(a => ChartPlan.Matches(a.Code, plan.TaxPayable)).Sum(a => a.CloseCr - a.CloseDr);
        if (tax > 0)
            items.Add(new("tax_payable", CheckLevel.Info, $"To'lanmagan soliqlar: {M(tax)}", "Soliq to'lov muddatlarini tekshiring."));
        else if (tax < 0)
            items.Add(new("tax_overpaid", CheckLevel.Info, $"Soliq ortiqcha to'langan: {M(-tax)}", "Keyingi to'lovga hisoblash yoki qaytarish so'rash mumkin."));

        // 8. Yangi provodka juftliklari: shu oyda bor, oldingi 12 oyda bo'lmagan Dt/Kt (xato hisob tanlangan bo'lishi mumkin)
        try
        {
            var history = new Period(month.From.AddYears(-1), month.From.AddDays(-1));
            var before = (await data.CorrTurnoversAsync(history, [], ct)).Select(c => (c.Dr, c.Cr)).ToHashSet();
            if (before.Count >= 20)
            {
                var fresh = (await data.CorrTurnoversAsync(month, [], ct))
                    .Where(c => c.Amount != 0 && c.Dr.Length > 0 && c.Cr.Length > 0 && !before.Contains((c.Dr, c.Cr)))
                    .GroupBy(c => (c.Dr, c.Cr)).Select(g => (g.Key.Dr, g.Key.Cr, Sum: g.Sum(c => c.Amount)))
                    .OrderByDescending(x => x.Sum).ToList();
                if (fresh.Count > 0)
                    items.Add(new("rare_pair", CheckLevel.Warn, $"Yangi provodka juftliklari — {fresh.Count} ta",
                        "Bu oy paydo bo'lgan, oldingi 12 oyda umuman uchramagan Dt/Kt juftliklari. Ko'pincha noto'g'ri hisob yoki operatsiya turi tanlangan; to'g'ri bo'lsa — e'tibor bermang.",
                        ["Dt", "Kt", "Summa"], fresh.Take(MaxRows).Select(f => R(f.Dr, f.Cr, M(f.Sum))).ToList()));
            }
        }
        catch (Exception e) when (e is ReportException or IshonchCore.OneC.OneCException)
        {
            items.Add(new("rare_pair", CheckLevel.Info, "Provodkalar profili tekshirilmadi", e.Message));
        }

        // 9. Kontragentlar ma'lumotnomasi: INN/JShShIR to'g'riligi va dublikatlar
        try
        {
            items.AddRange(PartyChecks(await data.PartiesAsync(ct)));
        }
        catch (ReportException e)
        {
            items.Add(new("party_cards", CheckLevel.Info, "Kontragentlar ma'lumotnomasi tekshirilmadi", e.Message));
        }

        if (!items.Any(i => i.Level is CheckLevel.Error or CheckLevel.Warn))
            items.Add(new("all_ok", CheckLevel.Ok, "Jiddiy muammo topilmadi", "Tekshirilgan qoidalar bo'yicha raqamlar joyida."));

        decimal Bal(IReadOnlyList<string> prefixes) => accounts.Where(a => ChartPlan.Matches(a.Code, prefixes)).Sum(a => a.CloseDr - a.CloseCr);
        var money = Bal(plan.Money);
        var kpis = new CheckKpis(Bal(plan.Cash), Bal(plan.Bank), recvTotal, payTotal, tax);
        return new CheckReport(date, data.Name, plan.Title,
            items.OrderBy(i => CheckLevel.Rank(i.Level)).ToList(), money, kpis);
    }

    static string M(decimal v) => ActDocument.Money(v);

    /// <summary>
    /// STIR (yuridik shaxs): 9 raqam, 2 yoki 3 bilan boshlanadi (yakka tartibdagi tadbirkorlar — 4..7 ham uchraydi);
    /// JShShIR (jismoniy shaxs): 14 raqam. Bo'sh — alohida holat.
    /// </summary>
    public static bool IsValidInn(string inn)
    {
        var d = new string((inn ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (d.Length == 0 || !d.All(char.IsAsciiDigit)) return false;
        return d.Length switch { 9 => d[0] is >= '2' and <= '7', 14 => d[0] is >= '3' and <= '6', _ => false };
    }

    /// <summary>Nom solishtirish uchun: kichik harf, tashkiliy-huquqiy shakl (MChJ, OOO, YaTT, LLC…) va belgilarsiz, kirill → lotin.</summary>
    public static string NormalizeName(string name)
    {
        var s = IshonchCore.Knowledge.KnowledgeBase.ToLatin((name ?? "").ToLowerInvariant().Replace('ё', 'е'));
        foreach (var ch in "\"'`ʻʼ‘’«»“”.,;:()+№#%-_/\\") s = s.Replace(ch, ' ');
        var stop = new HashSet<string> { "mchj", "ooo", "oao", "zao", "ao", "ajk", "yatt", "xk", "ip", "llc", "ltd", "chp", "ooo", "oaj", "qk", "dk", "uk" };
        return string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !stop.Contains(w)));
    }

    static IEnumerable<CheckItem> PartyChecks(IReadOnlyList<PartyCard> parties)
    {
        var empty = parties.Where(p => string.IsNullOrWhiteSpace(p.Inn)).ToList();
        var invalid = parties.Where(p => !string.IsNullOrWhiteSpace(p.Inn) && !IsValidInn(p.Inn)).ToList();
        if (invalid.Count > 0)
            yield return new("party_inn", CheckLevel.Warn, $"Noto'g'ri INN/JShShIR — {invalid.Count} ta kontragent",
                "STIR 9 raqam (2/3 bilan boshlanadi), JShShIR 14 raqam. Noto'g'ri INN bilan ESF va soliq solishtiruvi ishlamaydi.",
                ["Kontragent", "INN"], invalid.Take(MaxRows).Select(p => R(p.Name, p.Inn)).ToList());
        if (empty.Count > 0)
            yield return new("party_no_inn", CheckLevel.Info, $"INN kiritilmagan — {empty.Count} ta kontragent",
                "Jismoniy shaxslar va chet el kontragentlari uchun bu odatiy bo'lishi mumkin.",
                ["Kontragent"], empty.Take(MaxRows).Select(p => R(p.Name)).ToList());
        var dupInn = parties.Where(p => IsValidInn(p.Inn)).GroupBy(p => p.Inn.Trim()).Where(g => g.Count() > 1).ToList();
        if (dupInn.Count > 0)
            yield return new("party_dup_inn", CheckLevel.Warn, $"Bir xil INN li kontragentlar — {dupInn.Count} guruh",
                "Bir xil INN har doim xato emas (masalan filial). Ortiqchasini 1C da: Администрирование → Поиск и удаление дублей.",
                ["INN", "Kartalar"], dupInn.Take(MaxRows).Select(g => R(g.Key, string.Join(" | ", g.Select(p => p.Name)))).ToList());
        var dupName = parties.GroupBy(p => NormalizeName(p.Name)).Where(g => g.Key.Length > 2 && g.Count() > 1 && g.Select(p => p.Inn.Trim()).Distinct().Count() > 1).ToList();
        if (dupName.Count > 0)
            yield return new("party_dup_name", CheckLevel.Info, $"Nomi bir xil, INN i boshqa kontragentlar — {dupName.Count} guruh",
                "Bitta firma ikki marta kiritilgan bo'lishi mumkin (lotin/kirill yoki MChJ/ООО farqi).",
                ["Nom", "Kartalar (INN)"], dupName.Take(MaxRows).Select(g => R(g.First().Name, string.Join(" | ", g.Select(p => $"{p.Name} ({(p.Inn.Length > 0 ? p.Inn : "INN yo'q")})")))).ToList());
    }
    static IReadOnlyList<string> R(params string[] v) => v;

    /// <summary>Bitta baza natijasi — Excel uchun varaq.</summary>
    public static XlsxSheet Sheet(string firm, CheckReport r)
    {
        var s = new XlsxSheet(firm);
        s.Add(true, $"Tekshiruv: {firm}");
        s.Add(false, $"{r.Date:dd.MM.yyyy} holatiga · {r.Chart} · manba: {r.Source}");
        s.Add(false);
        s.Add(true, "Daraja", "Tekshiruv", "Tafsilot");
        foreach (var i in r.Items)
        {
            s.Add(false, LevelText(i.Level), i.Title, i.Detail);
            if (i.Rows is { Count: > 0 } rows)
                foreach (var row in rows) s.Add(false, ["", "  " + string.Join(" · ", row)]);
        }
        s.Widths.AddRange([14, 50, 90]);
        return s;
    }

    public static string LevelText(string level) => level switch
    {
        CheckLevel.Error => "Xato",
        CheckLevel.Warn => "Ogohlantirish",
        CheckLevel.Info => "Ma'lumot",
        _ => "Joyida",
    };
}

/// <summary>«Hamma firmalar» tekshiruvining bitta qatori.</summary>
public sealed record BatchCheckRow(string Id, string Firm, string Status, int Errors, int Warnings, string TopIssue, decimal? Money, string? Error, double Seconds);

public static class BatchChecks
{
    /// <summary>
    /// Bazalarni navbat bilan tekshiradi: bir vaqtda <paramref name="parallel"/> ta, har biriga vaqt chegarasi.
    /// Litsenziya band bo'lsa — oxirida ketma-ket yana bir marta urinadi.
    /// </summary>
    public static async Task<IReadOnlyList<BatchCheckRow>> RunAsync(
        IReadOnlyList<(string Id, string Firm)> bases, Func<string, CancellationToken, Task<CheckReport>> check,
        IProgress<BatchCheckRow>? progress = null, int parallel = 2, TimeSpan? perBase = null, CancellationToken ct = default)
    {
        var limit = perBase ?? TimeSpan.FromMinutes(5);
        var results = new BatchCheckRow?[bases.Count];
        using var gate = new SemaphoreSlim(Math.Max(1, parallel));

        async Task<BatchCheckRow> One((string Id, string Firm) b)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(limit);
            try
            {
                var r = await check(b.Id, cts.Token);
                return new(b.Id, b.Firm, r.Errors > 0 ? CheckLevel.Error : r.Warnings > 0 ? CheckLevel.Warn : CheckLevel.Ok,
                    r.Errors, r.Warnings, r.TopIssue, r.MoneyBalance, null, sw.Elapsed.TotalSeconds);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new(b.Id, b.Firm, "failed", 0, 0, "", null, $"Vaqt tugadi ({limit.TotalMinutes:0} daq)", sw.Elapsed.TotalSeconds);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return new(b.Id, b.Firm, "failed", 0, 0, "", null, e.Message, sw.Elapsed.TotalSeconds);
            }
        }

        var tasks = bases.Select(async (b, i) =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var row = await One(b);
                results[i] = row;
                progress?.Report(row);
            }
            finally { gate.Release(); }
        }).ToList();
        await Task.WhenAll(tasks);

        // Litsenziya band bo'lganlar — ketma-ket qayta
        for (var i = 0; i < bases.Count; i++)
        {
            if (results[i] is not { Status: "failed", Error: { } err } || !err.Contains("litsenziya", StringComparison.OrdinalIgnoreCase)) continue;
            ct.ThrowIfCancellationRequested();
            var row = await One(bases[i]);
            results[i] = row;
            progress?.Report(row);
        }
        return results.Select(r => r!).ToList();
    }

    public static byte[] Excel(IReadOnlyList<BatchCheckRow> rows, IReadOnlyList<(string Firm, CheckReport Report)> details, DateOnly date)
    {
        var summary = new XlsxSheet("Hamma firmalar");
        summary.Add(true, $"Hamma firmalar tekshiruvi — {date:dd.MM.yyyy}");
        summary.Add(false);
        summary.Add(true, "Firma", "Holat", "Xatolar", "Ogohlantirishlar", "Asosiy muammo", "Kassa + bank", "Izoh");
        foreach (var r in rows.OrderBy(r => r.Status switch { "failed" => 0, CheckLevel.Error => 1, CheckLevel.Warn => 2, _ => 3 }).ThenBy(r => r.Firm, StringComparer.CurrentCulture))
            summary.Add(false, r.Firm, StatusText(r.Status), r.Errors, r.Warnings, r.TopIssue, r.Money, r.Error ?? "");
        summary.Widths.AddRange([40, 16, 10, 16, 50, 18, 60]);
        return XlsxWriter.Write([summary, .. details.Select(d => BaseChecks.Sheet(d.Firm, d.Report))]);
    }

    public static string StatusText(string s) => s switch
    {
        "failed" => "Ulanmadi",
        CheckLevel.Error => "Xato bor",
        CheckLevel.Warn => "Ogohlantirish",
        _ => "Joyida",
    };
}
