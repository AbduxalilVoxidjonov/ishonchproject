using System.Globalization;
using System.Text.RegularExpressions;

namespace IshonchCore.Reports;

/// <summary>Qo'shimcha hisobotlar: hisob tahlili, ombor qoldig'i, asosiy vositalar, sotuv (ABC), qarzlar muddati.</summary>
public sealed partial class AccountingReports
{
    static readonly Regex AccountCode = new(@"^[0-9A-Za-z]{1,6}(\.[0-9A-Za-z]{1,4}){0,3}$", RegexOptions.Compiled);

    /// <summary>Hisob kodi to'g'ri ko'rinishdami (masalan 5010, 60.01) — so'rov parametri sifatida ishlatish uchun.</summary>
    public static bool IsAccountCode(string s) => AccountCode.IsMatch(s ?? "");

    static Dictionary<string, object?> Row(params (string Key, object? Value)[] cells)
    {
        var d = new Dictionary<string, object?>();
        foreach (var (k, v) in cells) d[k] = v;
        return d;
    }

    // ---- hisob tahlili (korrespondensiya bo'yicha) ------------------------------------------------

    /// <summary>
    /// Hisob tahlili: tanlangan hisob (va uning subhisoblari) qaysi hisoblar bilan qancha aylanma qilgan —
    /// Dt aylanma (korr. hisob kreditida) va Kt aylanma (korr. hisob debetida). Boshlang'ich va oxirgi qoldiq bilan.
    /// </summary>
    public async Task<ReportTable> AccountAnalysisAsync(Period period, string account, CancellationToken ct = default)
    {
        period.Validate();
        account = (account ?? "").Trim();
        if (!IsAccountCode(account)) throw new ReportException("Hisob kodi noto'g'ri (masalan 5010 yoki 60.01).");
        var corr = await data.CorrTurnoversAsync(period, [account], ct);
        bool Mine(string code) => code.StartsWith(account, StringComparison.Ordinal);

        var byCorr = new Dictionary<string, (decimal Dr, decimal Cr)>();
        foreach (var c in corr)
        {
            // Ichki o'tkazma (ikkala tomon ham shu hisob) — ikkala ustunga
            if (Mine(c.Dr)) { var v = byCorr.GetValueOrDefault(c.Cr); byCorr[c.Cr] = (v.Dr + c.Amount, v.Cr); }
            if (Mine(c.Cr)) { var v = byCorr.GetValueOrDefault(c.Dr); byCorr[c.Dr] = (v.Dr, v.Cr + c.Amount); }
        }
        var turnovers = await data.TurnoversAsync(period, ct);
        var mine = turnovers.Where(a => Mine(a.Code)).ToList();
        var opening = mine.Sum(a => a.OpenDr - a.OpenCr);
        var closing = mine.Sum(a => a.CloseDr - a.CloseCr);
        var names = turnovers.GroupBy(a => a.Code).ToDictionary(g => g.Key, g => g.First().Name);

        var rows = byCorr.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => (IReadOnlyDictionary<string, object?>)Row(("corr", kv.Key), ("name", names.GetValueOrDefault(kv.Key, "")), ("dr", kv.Value.Dr), ("cr", kv.Value.Cr)))
            .ToList();
        decimal dr = byCorr.Values.Sum(v => v.Dr), cr = byCorr.Values.Sum(v => v.Cr);
        var notes = new List<string>
        {
            $"Boshlang'ich qoldiq: {Money(opening)}; oxirgi qoldiq: {Money(closing)}.",
            "Dt aylanma — shu hisob debetiga (korr. hisob kreditidan); Kt aylanma — shu hisob kreditidan (korr. hisob debetiga).",
            $"Manba: {data.Name}.",
        };
        if (mine.Count > 0 && (mine.Sum(a => a.TurnDr) != dr || mine.Sum(a => a.TurnCr) != cr))
            notes.Insert(1, "Ichki o'tkazmalar (subhisoblar orasida) ikkala ustunda ham ko'rinadi.");
        return new ReportTable($"Hisob tahlili: {account} {names.GetValueOrDefault(account, "")}".TrimEnd(), period.ToString(),
        [
            new("corr", "Korr. hisob"), new("name", "Nomi"), new("dr", "Dt aylanma", ColumnKind.Money), new("cr", "Kt aylanma", ColumnKind.Money),
        ], rows, Row(("corr", ""), ("name", "Jami"), ("dr", dr), ("cr", cr)), notes);
    }

    // ---- ombor / asosiy vositalar ---------------------------------------------------------------

    /// <summary>Tovar va materiallar qoldig'i sanaga (hisob × nomenklatura): miqdor, summa, o'rtacha narx; manfiylar ajratiladi.</summary>
    public async Task<ReportTable> StockAsync(DateOnly date, CancellationToken ct = default)
    {
        var plan = await PlanAsync(ct);
        return await ItemsAsync(date, plan.Goods, "Ombor qoldig'i (tovar va materiallar)", "Nomenklatura",
            "Manfiy miqdor yoki summa — sotish kirimdan oldin sanalangan yoki kirim hujjati yo'q.", ct);
    }

    /// <summary>Asosiy vositalar boshlang'ich qiymati sanaga (BHMS 01xx).</summary>
    public async Task<ReportTable> FixedAssetsAsync(DateOnly date, CancellationToken ct = default)
    {
        var plan = await PlanAsync(ct);
        return await ItemsAsync(date, plan.FixedAssets, "Asosiy vositalar", "Asosiy vosita", null, ct);
    }

    async Task<ReportTable> ItemsAsync(DateOnly date, IReadOnlyList<string> prefixes, string title, string itemTitle, string? negativeHint, CancellationToken ct)
    {
        var items = (await data.SubcontoBalancesAsync(date, prefixes, ct)).Where(i => i.Qty != 0 || i.Amount != 0)
            .OrderBy(i => i.Account, StringComparer.Ordinal).ThenBy(i => i.Item, StringComparer.CurrentCulture).ToList();
        var negative = 0;
        var rows = items.Select(i =>
        {
            var r = Row(("account", i.Account), ("item", i.Item.Length == 0 ? "(subkontosiz)" : i.Item), ("qty", i.Qty == 0 ? null : i.Qty.ToString("0.###", CultureInfo.InvariantCulture)),
                ("price", i.Qty > 0 ? Math.Round(i.Amount / i.Qty, 2) : 0m), ("amount", i.Amount));
            if (i.Qty < 0 || i.Amount < 0) { r[ReportTable.ToneKey] = "warn"; negative++; }
            return (IReadOnlyDictionary<string, object?>)r;
        }).ToList();
        var notes = new List<string> { $"{items.Count} ta pozitsiya, {items.Select(i => i.Account).Distinct().Count()} ta hisob." };
        if (negativeHint is not null) notes.Add(negative > 0 ? $"{negative} ta pozitsiyada manfiy qoldiq. {negativeHint}" : "Manfiy qoldiq yo'q.");
        notes.Add($"Manba: {data.Name}.");
        return new ReportTable(title, $"{date:dd.MM.yyyy} holatiga · {string.Join(", ", prefixes)}…",
        [
            new("account", "Hisob"), new("item", itemTitle), new("qty", "Miqdor"), new("price", "O'rtacha narx", ColumnKind.Money), new("amount", "Summa", ColumnKind.Money),
        ], rows, Row(("account", ""), ("item", "Jami"), ("qty", ""), ("price", 0m), ("amount", items.Sum(i => i.Amount))), notes);
    }

    // ---- sotuv (xaridorlar bo'yicha) ------------------------------------------------------------

    /// <summary>
    /// Sotuv xaridorlar bo'yicha: xaridorlar hisobining (BHMS 4010 / rus 62) debet aylanmasi — jo'natilgan summa (QQS bilan),
    /// ulushi, ABC sinfi (80% / 15% / 5%) va oldingi xuddi shunday uzunlikdagi davr bilan solishtirish.
    /// </summary>
    public async Task<ReportTable> SalesAsync(Period period, CancellationToken ct = default)
    {
        period.Validate();
        var plan = await PlanAsync(ct);
        var buyers = plan.Receivables.Take(1).ToList(); // 4010 yoki 62 — berilgan avanslar (4310) emas
        var days = period.To.DayNumber - period.From.DayNumber + 1;
        var prev = new Period(period.From.AddDays(-days), period.From.AddDays(-1));
        var now = (await data.PartyTurnoversAsync(period, buyers, false, ct)).GroupBy(p => p.Party).ToDictionary(g => g.Key, g => g.Sum(p => p.Dr));
        var before = (await data.PartyTurnoversAsync(prev, buyers, false, ct)).GroupBy(p => p.Party).ToDictionary(g => g.Key, g => g.Sum(p => p.Dr));
        var total = now.Values.Where(v => v > 0).Sum();
        decimal running = 0;
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var (party, sum) in now.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value))
        {
            running += sum;
            var share = total == 0 ? 0 : sum / total;
            var cls = total == 0 ? "" : running - sum < total * 0.8m ? "A" : running - sum < total * 0.95m ? "B" : "C";
            var old = before.GetValueOrDefault(party);
            rows.Add(Row(("party", party.Length == 0 ? "(kontragentsiz)" : party), ("sum", sum), ("share", share.ToString("P1", CultureInfo.InvariantCulture)),
                ("abc", cls), ("prev", old), ("change", old == 0 ? "yangi" : ((sum - old) / old).ToString("+0%;-0%;0%", CultureInfo.InvariantCulture))));
        }
        var lost = before.Where(kv => kv.Value > 0 && !now.ContainsKey(kv.Key)).OrderByDescending(kv => kv.Value).ToList();
        var prevTotal = before.Values.Where(v => v > 0).Sum();
        var notes = new List<string>
        {
            $"Jami: {Money(total)} ({rows.Count} ta xaridor); oldingi davr ({prev}): {Money(prevTotal)}" +
            (prevTotal > 0 ? $", o'zgarish {((total - prevTotal) / prevTotal).ToString("+0.0%;-0.0%;0%", CultureInfo.InvariantCulture)}." : "."),
            $"A sinfi — sotuvning 80% ini beradigan {rows.Count(r => (string?)r["abc"] == "A")} ta xaridor.",
            "Summa — xaridorlar hisobi debet aylanmasi (jo'natish, QQS bilan).",
        };
        if (lost.Count > 0) notes.Add($"Oldingi davrda bo'lib, bu davrda xarid qilmagan: {lost.Count} ta (masalan {string.Join(", ", lost.Take(3).Select(l => l.Key))}).");
        notes.Add($"Manba: {data.Name}.");
        return new ReportTable("Sotuv — xaridorlar bo'yicha (ABC)", $"{period} · {string.Join(", ", buyers)}",
        [
            new("party", "Xaridor"), new("sum", "Sotuv", ColumnKind.Money), new("share", "Ulush"), new("abc", "ABC"),
            new("prev", "Oldingi davr", ColumnKind.Money), new("change", "O'zgarish"),
        ], rows, Row(("party", "Jami"), ("sum", total), ("share", "100%"), ("abc", ""), ("prev", prevTotal), ("change", "")), notes);
    }

    // ---- qarzlar muddati (FIFO) -------------------------------------------------------------------

    /// <summary>
    /// Debitorlik muddati: har xaridorning sanadagi qarzi oxirgi jo'natishlarga (FIFO) taqsimlanadi va necha kundan beri
    /// to'lanmagani bo'yicha guruhlanadi: 0–30, 31–60, 61–90, 90+ kun. Oxirgi 12 oy harakatlari ko'riladi.
    /// </summary>
    public async Task<ReportTable> DebtAgingAsync(DateOnly date, CancellationToken ct = default)
    {
        var plan = await PlanAsync(ct);
        var buyers = plan.Receivables.Take(1).ToList();
        var balances = (await data.PartyBalancesAsync(date, buyers, ct)).GroupBy(b => b.Party).ToDictionary(g => g.Key, g => g.Sum(b => b.Dr - b.Cr));
        var window = new Period(date.AddYears(-1).AddDays(1), date);
        var moves = (await data.PartyTurnoversAsync(window, buyers, true, ct)).Where(m => m.Day is not null && m.Dr > 0)
            .GroupBy(m => m.Party).ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.Day).ToList());

        var buckets = new[] { "d30", "d60", "d90", "d90p" };
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        var totals = buckets.ToDictionary(b => b, _ => 0m);
        decimal older = 0;
        foreach (var (party, debt) in balances.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value))
        {
            var left = debt;
            var parts = buckets.ToDictionary(b => b, _ => 0m);
            var oldest = 0;
            foreach (var m in moves.GetValueOrDefault(party) ?? [])
            {
                if (left <= 0) break;
                var take = Math.Min(left, m.Dr);
                var age = date.DayNumber - m.Day!.Value.DayNumber;
                parts[age <= 30 ? "d30" : age <= 60 ? "d60" : age <= 90 ? "d90" : "d90p"] += take;
                oldest = Math.Max(oldest, age);
                left -= take;
            }
            if (left > 0) { parts["d90p"] += left; older += left; oldest = Math.Max(oldest, 366); } // 12 oydan oldingi qarz
            foreach (var b in buckets) totals[b] += parts[b];
            var r = Row(("party", party.Length == 0 ? "(kontragentsiz)" : party), ("debt", debt), ("d30", parts["d30"]), ("d60", parts["d60"]), ("d90", parts["d90"]),
                ("d90p", parts["d90p"]), ("days", oldest > 365 ? "365+" : oldest.ToString(CultureInfo.InvariantCulture)));
            if (parts["d90p"] > 0) r[ReportTable.ToneKey] = "warn";
            rows.Add(r);
        }
        var sum = rows.Sum(r => (decimal)r["debt"]!);
        var advances = balances.Where(kv => kv.Value < 0).Sum(kv => -kv.Value);
        var notes = new List<string>
        {
            $"90 kundan oshgan: {Money(totals["d90p"])} ({(sum == 0 ? 0 : totals["d90p"] / sum):P0}). Bu xaridorlarga akt sverka va qarz xati yuboring.",
            "Qarz oxirgi jo'natishlarga taqsimlanadi (FIFO): eng eski to'lanmagan jo'natishdan buyon o'tgan kunlar.",
        };
        if (older > 0) notes.Add($"{Money(older)} — 12 oydan oldingi jo'natishlar (90+ ga kiritildi).");
        if (advances > 0) notes.Add($"Xaridorlardan olingan avans (kredit qoldiq): {Money(advances)} — bu jadvalga kirmaydi.");
        notes.Add($"Manba: {data.Name}.");
        return new ReportTable("Debitorlik muddati (FIFO)", $"{date:dd.MM.yyyy} holatiga · {string.Join(", ", buyers)}",
        [
            new("party", "Xaridor"), new("debt", "Qarz", ColumnKind.Money), new("d30", "0–30 kun", ColumnKind.Money), new("d60", "31–60", ColumnKind.Money),
            new("d90", "61–90", ColumnKind.Money), new("d90p", "90+", ColumnKind.Money), new("days", "Eng eski (kun)"),
        ], rows,
        Row(("party", $"Jami: {rows.Count} ta"), ("debt", sum), ("d30", totals["d30"]), ("d60", totals["d60"]), ("d90", totals["d90"]), ("d90p", totals["d90p"]), ("days", "")),
        notes);
    }

    static string Money(decimal v) => IshonchCore.Office.ActDocument.Money(v);
}
