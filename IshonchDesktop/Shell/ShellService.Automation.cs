using IshonchCore.Automation;
using IshonchCore.OneC.Com;
using IshonchCore.Reports;
using IshonchDesktop.Models;

namespace IshonchDesktop.Shell;

/// <summary>
/// BuxgalteriyaOfisi dan olingan bo'limlar: «Ko'p baza ОСВ» (faqat o'qish), «Bank o'tkazish» va «Kirim to'ldirish»
/// (1C ga yozadi: avval tekshirish, keyin tasdiq bilan faqat tayyorlari). Yozish — COM fon vazifasi orqali.
/// </summary>
public abstract partial class ShellService
{
    // ---- Ko'p baza ОСВ ----------------------------------------------------------------------------------

    CancellationTokenSource? multiOsvCts;

    /// <summary>Ko'p bazali yig'ish uchun bazalar: 1C login saqlangan (COM/OData) yoki «1C oynasi» rejimidagilar.</summary>
    HashSet<BaseEntry> OsvBases() =>
        store.Bases.Where(b => (Prefs(b)?.User is { Length: > 0 } && Password(b) is not null) || Prefs(b)?.Mode == "web").ToHashSet();

    /// <summary>
    /// Vedomost: avval COM; COM ishlamasa yoki baza «1C oynasi» rejimida bo'lsa — 1C veb-mijozi (oyna) orqali o'sha bazadan olinadi.
    /// </summary>
    async Task<ReportTable> VedomostAsync(BaseEntry b, Period period, CancellationToken ct)
    {
        var conn = Connect(b);
        if (conn.Runner is not null)
        {
            try { return await conn.Reports.TrialBalanceAsync(period, ct); }
            catch (Exception e) when (e is not OperationCanceledException && WebReports(b) is not null)
            {
                Log.Write($"Vedomost {b.Db}: COM ishlamadi ({e.Message}) — 1C oynasi orqali olinadi");
            }
        }
        var web = WebReports(b) ?? throw new ShellException("COM ishlamadi, 1C oynasi (veb-mijoz) esa bu kompyuterda yo'q.");
        var t = await new AccountingReports(new WebClientAccountingData(web)).TrialBalanceAsync(period, ct);
        return t with { Notes = [.. t.Notes, "Manba: 1C oynasi (COM orqali olib bo'lmadi)."] };
    }

    public IReadOnlyList<ReadyBaseDto> MultiOsvBases() =>
        store.Bases.OrderBy(b => b.Firm, StringComparer.CurrentCulture)
            .Select(b => new ReadyBaseDto(b.Id, b.Firm, b.Db, OsvBases().Contains(b))).ToList();

    public async Task<MultiOsvDto> RunMultiOsvAsync(IReadOnlyList<int> ids, Period period, string account, string kind, CancellationToken ct)
    {
        if (multiOsvCts is not null) throw new ShellException("ОСВ yig'ish allaqachon ketmoqda.");
        period.Validate();
        if (kind is not ("vedomost" or "dtkt") && !AccountOsv.IsValidAccount(account)) throw new ShellException("Hisob kodi noto'g'ri (masalan 2900 yoki 4010).");
        var ready = OsvBases().ToDictionary(b => b.Id);
        var bases = ids.Distinct().Select(id => ready.GetValueOrDefault(id)).OfType<BaseEntry>().ToList();
        if (bases.Count == 0) throw new ShellException("Bazalar tanlanmagan (faqat 1C login va paroli saqlangan bazalar).");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        multiOsvCts = cts;
        var results = new AccountOsvResult?[bases.Count];
        var rows = new MultiOsvRowDto?[bases.Count];
        var started = DateTime.Now;
        try
        {
            using var gate = new SemaphoreSlim(MaxOpenCom);
            var tasks = bases.Select(async (b, i) =>
            {
                await gate.WaitAsync(cts.Token);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    Post("multiOsv.progress", new MultiOsvRowDto(b.Id, b.Firm, b.Db, "running", 0, null, null, null, 0));
                    using var one = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    one.CancelAfter(TimeSpan.FromMinutes(5));
                    try
                    {
                        // 1C ulanishlari lug'ati UI oqimiga tegishli — ulanish va so'rov shu yerda
                        var t = await OnUi(async () =>
                        {
                            // Vedomost va material — faqat COM orqali (OData da bu so'rovlar yo'q)
                            if (kind == "vedomost") return await VedomostAsync(b, period, one.Token);
                            // Material hisobot — faqat COM (1C oynasida bunday so'rov yo'q)
                            if (kind is "material" or "dtkt" && Connect(b).Runner is null)
                                throw new ShellException((kind == "dtkt" ? "Dt--Kt" : "Tovar astatka") + " faqat COM orqali: Sozlamalar → 1C bazalari → rejim «Avtomatik» yoki «COM».");
                            var rep = Reports(b);
                            return kind switch
                            {
                                "material" => await MaterialReport.BuildAsync(rep.Data, period, account, one.Token),
                                "dtkt" => await DtKtReport.BuildAsync(rep.Data, period, one.Token),
                                _ => await AccountOsv.BuildAsync(rep.Data, period, account, one.Token),
                            };
                        });
                        results[i] = new AccountOsvResult(b.Firm, b.Db, t, null, sw.Elapsed.TotalSeconds);
                        var tot = t.Totals;
                        rows[i] = new MultiOsvRowDto(b.Id, b.Firm, b.Db, "ok", t.Rows.Count,
                            tot?["closeDr"] as decimal?, tot?["closeCr"] as decimal?, null, sw.Elapsed.TotalSeconds);
                    }
                    catch (Exception e) when (e is not OperationCanceledException || !cts.IsCancellationRequested)
                    {
                        var msg = e is OperationCanceledException ? "Vaqt tugadi (5 daq)" : e.Message;
                        results[i] = new AccountOsvResult(b.Firm, b.Db, null, msg, sw.Elapsed.TotalSeconds);
                        rows[i] = new MultiOsvRowDto(b.Id, b.Firm, b.Db, "failed", 0, null, null, msg, sw.Elapsed.TotalSeconds);
                    }
                    Post("multiOsv.progress", rows[i]);
                }
                finally
                {
                    gate.Release();
                    // Ulanish ochiq qoladi: keyingi yig'ish (masalan chorak → butun yil) 1C ni qayta ishga tushirib kutmaydi.
                    // Litsenziyani bo'shatish: 10 daqiqa ishlatilmasa yopiladi, limitdan oshsa eng eskisi yopiladi (MakeRoomForCom).
                }
            }).ToList();
            try { await Task.WhenAll(tasks); }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { /* to'xtatildi — tayyorlari saqlanadi */ }

            var done = results.OfType<AccountOsvResult>().ToList();
            var list = rows.OfType<MultiOsvRowDto>().ToList();
            SavedFileDto? file = null;
            if (done.Any(r => r.Table is not null))
            {
                var label = kind switch { "vedomost" => "Vedomost (ОСВ)", "material" => $"Tovar astatka {account}", "dtkt" => "Dt--Kt", _ => $"ОСВ {account}" };
                var name = $"{label} {period.From:yyyy-MM-dd}_{period.To:yyyy-MM-dd} ({done.Count} firma).xlsx";
                var path = SaveFile("Hisobotlar", name, kind == "material" ? MaterialReport.Excel(done, account, period) : AccountOsv.Excel(done, kind == "vedomost" ? "hamma hisob" : kind == "dtkt" ? DtKtReport.AccountsLabel : account, period));
                file = new SavedFileDto(path, Path.GetFileName(path), false);
                if (kind is "vedomost" or "material" or "dtkt")
                {
                    var jsonDone = kind == "vedomost" ? done.Select(r => r with { Table = r.Table is null ? null : VedomostJson(r.Table) }).ToList() : done;
                    File.WriteAllText(Path.ChangeExtension(path, ".json"), MaterialReport.Json(jsonDone), System.Text.Encoding.UTF8);
                }
            }
            Log.Write($"Ko'p baza ОСВ {account} {period}: {list.Count(r => r.Status == "ok")}/{bases.Count} baza, {(DateTime.Now - started).TotalMinutes:0.0} daq");
            journal.Append("multiOsv", "", $"ОСВ по счету {account} — {bases.Count} baza", cts.IsCancellationRequested ? "cancelled" : "done", file?.Path ?? "");
            return new MultiOsvDto(list, file);
        }
        finally
        {
            multiOsvCts = null;
        }
    }

    /// <summary>JSON uchun maydon nomlari ОСВ spetsifikatsiyasi bo'yicha (AccountCode, StartDebit, …).</summary>
    static ReportTable VedomostJson(ReportTable t)
    {
        var map = new Dictionary<string, string>
        {
            ["code"] = "AccountCode", ["name"] = "AccountName", ["openDr"] = "StartDebit", ["openCr"] = "StartCredit",
            ["turnDr"] = "TurnoverDebit", ["turnCr"] = "TurnoverCredit", ["closeDr"] = "EndDebit", ["closeCr"] = "EndCredit",
        };
        var rows = t.Rows.Select(r => (IReadOnlyDictionary<string, object?>)map.ToDictionary(kv => kv.Value, kv => r.GetValueOrDefault(kv.Key))).ToList();
        return t with { Rows = rows };
    }

    public void CancelMultiOsv() => multiOsvCts?.Cancel();

    // ---- Bank o'tkazish va Kirim to'ldirish ---------------------------------------------------------------

    CancellationTokenSource? docJobCts;

    /// <summary>Bank qoidalari fayli (%APPDATA%\Ishonch\bank-qoidalar.json); yo'q bo'lsa — dastlabkisi yoziladi.</summary>
    public static string BankRulesPath() => BankPosting.EnsureRulesFile(Paths.AppData);

    /// <summary>Qoidalar faylini tahrirlash uchun ochish (Windows: Bloknot).</summary>
    public virtual void OpenBankRules() => Reveal(BankRulesPath());

    ComWorkerRunner ComFor(BaseEntry b) =>
        Connect(b).Runner ?? throw new ShellException("Bu amal 1C ga COM orqali ulanishni talab qiladi: Sozlamalar → 1C bazalari → rejim «Avtomatik» yoki «COM».");

    public async Task<ReportTable> BankPostAsync(BaseEntry b, Period period, IReadOnlyList<string>? ids, CancellationToken ct)
    {
        period.Validate();
        var rules = BankPosting.Load(BankRulesPath()).Rules;
        return await DocJobAsync(b, "bank", "Bank o'tkazish", period, ids,
            BankPosting.Code, BankPosting.Args(period, rules, ids), BankPosting.Notes(ids is not null), ct);
    }

    public async Task<IReadOnlyList<string>> PurchaseWarehousesAsync(BaseEntry b, CancellationToken ct)
    {
        var t = await ComFor(b).QueryAsync(PurchaseFill.WarehousesQuery, [], ct);
        var i = t.Index("Наименование");
        return t.Rows.Select(r => Convert.ToString(r[i])?.Trim() ?? "").Where(s => s.Length > 0).Distinct().ToList();
    }

    public async Task<ReportTable> PurchaseFillAsync(BaseEntry b, Period period, PurchaseOptionsDto o, IReadOnlyList<string>? ids, CancellationToken ct)
    {
        period.Validate();
        var words = o.Words.Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var opt = new PurchaseOptions(o.Marked, o.Unmarked, o.Furniture, o.Division, words.Length > 0 ? words : PurchaseOptions.DefaultFurnitureWords, o.Months);
        opt.Validate();
        return await DocJobAsync(b, "purchase", "Kirim to'ldirish", period, ids,
            PurchaseFill.Code, PurchaseFill.Args(period, opt, ids), PurchaseFill.Notes(ids is not null), ct);
    }

    public void CancelDocJob() => docJobCts?.Cancel();

    /// <summary>
    /// Tekshirish (ids null) yoki bajarish: 1C kodi fon vazifasida, har hujjat natijasi «automation.progress» hodisasi bilan.
    /// Bajarishda — «1C ga yozishga ruxsat» yoqilgan bo'lishi va baza 1C ning tranzaksiya rejimida bo'lmasligi shart.
    /// </summary>
    async Task<ReportTable> DocJobAsync(BaseEntry b, string kind, string title, Period period, IReadOnlyList<string>? ids,
        string code, object args, IReadOnlyList<string> notes, CancellationToken ct)
    {
        var write = ids is not null;
        if (write)
        {
            if (!settings.AllowWrite)
                throw new ShellException("1C ga yozish o'chirilgan. Yordam → Sozlamalar → «1C ga yozishga ruxsat» ni yoqing.");
            if (ids!.Count == 0) throw new ShellException("Bajarish uchun «Tayyor» hujjat yo'q — avval tekshiring.");
            if (ids.Count > DocAutomation.MaxIds) throw new ShellException($"Bir martada ko'pi bilan {DocAutomation.MaxIds} ta hujjat.");
        }
        if (docJobCts is not null) throw new ShellException("Boshqa 1C ishi ketmoqda — tugashini kuting yoki to'xtating.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        docJobCts = cts;
        var started = DateTime.Now;
        try
        {
            var com = ComFor(b);
            if (write && await DocAutomation.WriteBlockedAsync(com, cts.Token) is { } blocked) throw new ShellException(blocked);
            var n = 0;
            var (docs, errors, cancelled) = await DocAutomation.RunAsync(com, code, args,
                d => Post("automation.progress", new { kind, count = ++n, number = d.Number, status = d.Status }), cts.Token);
            Log.Write($"{title} {(write ? "bajarish" : "tekshirish")} {b.Db} {period}: {docs.Count} hujjat, {(DateTime.Now - started).TotalSeconds:0} s" +
                (errors.Count > 0 ? " — " + string.Join("; ", errors) : ""));
            if (write)
                foreach (var d in docs)
                    journal.Append("1c.write", BaseName(b), $"{title}: {d.Kind} № {d.Number} ({d.Party})", d.Status, d.Detail);
            if (docs.Count == 0 && errors.Count > 0) throw new ShellException(string.Join(" ", errors));
            var t = DocAutomation.ToTable($"{title} — {(write ? "natija" : "tekshiruv")}", period, docs, errors, write, cancelled, notes);
            return Remember(b, t);
        }
        finally
        {
            docJobCts = null;
        }
    }
}
