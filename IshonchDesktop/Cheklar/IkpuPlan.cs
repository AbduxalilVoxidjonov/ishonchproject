using System.Globalization;
using IshonchCore.Office;

namespace IshonchDesktop.Cheklar;

/// <summary>Qizargan chek qatori uchun bitta tavsiya: shu IKPU dan q miqdor qo'yiladi (Pref — IKPU kodining umumiy boshi uzunligi).</summary>
public sealed record PlanPiece(string Donor, double Q, int Pref, bool SameKind);

/// <summary>Kirimdan ko'p (yoki kirimsiz) sotilgan chek qatori: Excess — shundan qizargan miqdor, Pieces — qaysi IKPU larga qo'yish tavsiya etiladi.</summary>
public sealed class PlanLine(SaleLine line, double excess, bool forInvoice = false)
{
    /// <summary>true — chek o'zi oshmagan, lekin shu IKPU fakturada chiqib ketgani uchun tovar bo'shatiladi.</summary>
    public bool ForInvoice { get; } = forInvoice;
    public SaleLine Line { get; } = line;
    public double Excess { get; } = excess;
    public List<PlanPiece> Pieces { get; } = [];
    public double Unplaced { get { var u = Math.Round(Excess - Pieces.Sum(p => p.Q), 3); return u > IkpuLimit.Tol ? u : 0; } }
}

public sealed class PlanResult
{
    public List<PlanLine> Lines { get; } = [];
    public Dictionary<string, double> Used { get; } = new(StringComparer.Ordinal);
    public Dictionary<(string Ikpu, string Month), double> UsedByMonth { get; } = [];
    /// <summary>Xato miqdorli (miqdori narxiga teng yoki mavjud tovardan juda ko'p) chek qatorlari soni — ularga tegilmaydi.</summary>
    public int Junk { get; set; }
    /// <summary>Miqdori narxiga teng (xato) chek qatorlari: asl qator → miqdori 1 ga tuzatilgani. Qator summasi (narx) o'zgarmaydi.</summary>
    public Dictionary<SaleLine, SaleLine> Fix { get; } = new(ReferenceEqualityComparer.Instance);
    public Dictionary<SaleLine, SaleLine> Orig { get; } = new(ReferenceEqualityComparer.Instance);
    /// <summary>Fix ichidan: miqdori narxiga teng emas, lekin g'ayritabiiy ko'p bo'lgani uchun 1 ga tuzatilganlar (taxminiy).</summary>
    public HashSet<SaleLine> Guess { get; } = new(ReferenceEqualityComparer.Instance);
}

/// <summary>
/// Almashtirish rejasi. Har IKPU uchun kunma-kun qoldiq yuritiladi (1C boshlang'ich qoldig'i + Didox kirimi − cheklar − fakturadagi chiqim);
/// kirim o'z kunidan boshlab hisobga olinadi — kirim kunidan oldingi chekka u IKPU qo'yilmaydi. Qizargan chek qatoriga (kirimdan ko'p yoki
/// kirimsiz sotilgan) shu sana va vaqtda yetarli qoldig'i bor va keyingi kunlarda ham qizarib ketmaydigan IKPU tanlanadi:
/// avval kodi eng o'xshash (bir guruh), topilmasa — boshqa guruhdan. Tanlangan IKPU qoldig'i rejada kamayib boradi.
/// </summary>
public static class IkpuPlan
{
    const double Eps = 1e-9;
    const double BigLine = 1000;

    sealed class Tl
    {
        public string Ikpu = "";
        public List<string> Keys = [];
        public List<double> Bal = [];
        double[] suf = [];

        public void Reindex()
        {
            suf = new double[Bal.Count + 1];
            suf[Bal.Count] = double.PositiveInfinity;
            for (var i = Bal.Count - 1; i >= 0; i--) suf[i] = Math.Min(suf[i + 1], Bal[i]);
        }

        // t vaqtida chekka qo'yish mumkin bo'lgan miqdor: t gacha qoldiq va undan keyingi barcha nuqtalardagi qoldiqning kichigi
        int After(string t)
        {
            int lo = 0, hi = Keys.Count;
            while (lo < hi) { var mid = (lo + hi) / 2; if (string.CompareOrdinal(Keys[mid], t) <= 0) lo = mid + 1; else hi = mid; }
            return lo;
        }

        public double Cap(string t)
        {
            var i = After(t);
            var before = i > 0 ? Bal[i - 1] : 0;
            var c = Math.Min(before, suf[i]);
            return c > Eps ? c : 0;
        }

        public int Take(string t, double q)
        {
            var i = After(t);
            var before = i > 0 ? Bal[i - 1] : 0;
            for (var j = i; j < Bal.Count; j++) Bal[j] -= q;
            Keys.Insert(i, t);
            Bal.Insert(i, before - q);
            Reindex();
            return i;
        }

        /// <summary>Take ni bekor qiladi (i — Take qaytargan joy).</summary>
        public void Undo(int i, double q)
        {
            Keys.RemoveAt(i);
            Bal.RemoveAt(i);
            for (var j = i; j < Bal.Count; j++) Bal[j] += q;
            Reindex();
        }
    }

    /// <summary>
    /// «Миқдори» ga summa yozilgan (miqdor = narx): bunday qator miqdori 1 ga tuzatiladi (summa o'zgarmaydi).
    /// </summary>
    internal static bool IsQtyPrice(SaleLine l) => l.Q > 1 && Math.Abs(l.Q - l.Price) < 0.01;

    /// <summary>
    /// Boshqa xato miqdor: bu IKPU ga hamma vaqt kirgan tovardan ham ancha ko'p (>1000). Bunday chekka tegilmaydi (qo'lda tuzatiladi)
    /// va u sabab qizargan boshqa to'g'ri cheklar ham o'zgartirilmaydi.
    /// </summary>
    static bool Junk(SaleLine l, IkpuRow r) => l.Q > BigLine && l.Q > r.TotK;

    static int Common(string a, string b)
    {
        var n = Math.Min(a.Length, b.Length);
        var i = 0;
        while (i < n && a[i] == b[i]) i++;
        return i;
    }

    public static string Group(int pref) => pref >= 7 ? "Bir guruh" : pref >= 3 ? "Yaqin guruh" : "Boshqa guruh";

    public static PlanResult Build(IkpuResult res, SalesData sales)
    {
        if (!res.HasKirim || !res.Summary.HasDays)
            throw new IkpuLimitException("Tavsiya uchun Didox kirim reestri (kunma-kun kirim) kerak — kirim yuklanmagan.");
        var plan = new PlanResult();
        // miqdori narxiga teng qatorlar avval 1 ga tuzatiladi, qolgan hisob shu bilan ketadi
        var norm = new List<SaleLine>(sales.Lines.Count);
        foreach (var l in sales.Lines)
        {
            if (!IsQtyPrice(l)) { norm.Add(l); continue; }
            var nl = l with { Q = 1 };
            plan.Fix[l] = nl; plan.Orig[nl] = l;
            norm.Add(nl);
        }
        var linesBy = norm.GroupBy(l => l.Ikpu, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var tls = new Dictionary<string, Tl>(StringComparer.Ordinal);
        var problems = new List<(PlanLine P, string Key)>();
        var kinds = res.Rows.ToDictionary(r => r.Ikpu, r => r.Kind, StringComparer.Ordinal);

        var junk = 0;

        // Bir chekda g'ayritabiiy ko'p miqdor (odatda 1 dona sotiladigan tovardan yuzlab/minglab): qoldiqdan oshgan bo'lsa — 1 ga tuzatiladi
        static double Median(List<double> xs) { if (xs.Count == 0) return 0; xs.Sort(); return xs[xs.Count / 2]; }
        bool Suspicious(SaleLine l, double typQ, double typP) =>
            l.Q >= 5 && ((typP > 0
                    ? l.Q >= 20 && l.Q >= 10 * Math.Max(typQ, 1) && l.Price / l.Q < typP / 3   // miqdor g'ayritabiiy ko'p va 1 donasining narxi odatdagidan ancha arzon
                    : l.Q >= 100 && l.Q >= 10 * Math.Max(typQ, 1))
                || (typP > 0 && l.Price / l.Q < typP / 20));

        void RowPass(IkpuRow r, List<(PlanLine P, string Key)> outProblems, out int junkCount)
        {
            var ev = new List<(string Key, double V, SaleLine? L)>();
            if (r.Open > Eps) ev.Add(("0000", r.Open, null));
            if (r.Days is not null) foreach (var d in r.Days) ev.Add((d.Key, d.Value, null));
            if (r.ChDays is not null) foreach (var d in r.ChDays) ev.Add((d.Key, -d.Value, null));
            if (linesBy.TryGetValue(r.Ikpu, out var ls)) foreach (var l in ls) ev.Add((IkpuLimit.SaleKey(l), -l.Q, l));
            ev.Sort((a, b) => { var c = string.CompareOrdinal(a.Key, b.Key); return c != 0 ? c : b.V.CompareTo(a.V); });

            // Donor sifatida: barcha qatorlar (xatolari ham) bilan kun bo'yicha qoldiq — minus keyingi kunlarga o'tmaydi
            var tl = new Tl { Ikpu = r.Ikpu };
            double acc = 0;
            foreach (var (key, v, _) in ev)
            {
                acc += v;
                if (acc < -IkpuLimit.Tol) acc = 0;
                tl.Keys.Add(key); tl.Bal.Add(acc);
            }
            tl.Reindex();
            var hasKirim = r.Open > Eps || r.Days is { Count: > 0 };
            if (hasKirim) tls[r.Ikpu] = tl; else tls.Remove(r.Ikpu);

            // Nimani o'zgartirish kerak: xato miqdorli qatorlarsiz hisoblanadi — ular sabab qizargan to'g'ri cheklarga tegilmaydi
            var det = ev.Where(e => e.L is null || !Junk(e.L, r)).ToList();
            junkCount = ev.Count(e => e.L is { } jl && Junk(jl, r) && string.CompareOrdinal(jl.M, res.P1) >= 0 && string.CompareOrdinal(jl.M, res.P2) <= 0);
            if (!hasKirim)
            {
                // kirimi umuman yo'q IKPU: uning davrdagi har bir sotuv qatori to'liq qizil — boshqa IKPU ga o'tkazish kerak
                foreach (var (_, _, l) in det)
                    if (l is { Q: > Eps } && string.CompareOrdinal(l.M, res.P1) >= 0 && string.CompareOrdinal(l.M, res.P2) <= 0)
                        outProblems.Add((new PlanLine(l, Math.Round(l.Q, 3)), IkpuLimit.SaleKey(l)));
                return;
            }
            double bal = 0;
            var prior = new List<(SaleLine L, double Left)>();   // shu IKPU ning oldingi chek qatorlari (oxirgi nol-tushishdan keyingi)
            for (var i = 0; i < det.Count; i++)
            {
                var (key, v, l) = det[i];
                bal += v;
                if (l is { Q: > 0 } && v < 0) prior.Add((l, l.Q));
                if (bal < -IkpuLimit.Tol)
                {
                    var need = -bal;
                    // 1) shu chek qatorining o'zi oshgan bo'lsa — oshgan qismi boshqa IKPU ga
                    if (l is { Q: > 0 } && string.CompareOrdinal(l.M, res.P1) >= 0 && string.CompareOrdinal(l.M, res.P2) <= 0)
                    {
                        var t = Math.Min(l.Q, need);
                        outProblems.Add((new PlanLine(l, Math.Round(t, 3)), IkpuLimit.SaleKey(l)));
                        prior[^1] = (l, l.Q - t);
                        need -= t; bal += t;
                    }
                    // 2) faktura (qaytarib bo'lmaydi) qoldiqdan ko'p chiqqan bo'lsa — shu sanadan oldingi cheklardagi shu IKPU ni
                    //    (oxirgisidan boshlab) boshqa IKPU larga o'tkazib, faktura uchun tovar bo'shatiladi
                    for (var j = prior.Count - 1; j >= 0 && need > Eps; j--)
                    {
                        var (pl, left) = prior[j];
                        if (ReferenceEquals(pl, l) || left <= Eps) continue;
                        var t = Math.Min(left, need);
                        outProblems.Add((new PlanLine(pl, Math.Round(t, 3), forInvoice: true), IkpuLimit.SaleKey(pl)));
                        prior[j] = (pl, left - t);
                        need -= t; bal += t;
                    }
                    if (need > Eps) { bal = 0; prior.Clear(); }   // hal bo'lmaydigan qism — minus keyingi kunlarga o'tmaydi
                    else bal = Math.Max(bal, 0);
                }
            }
        }

        foreach (var r in res.Rows)
        {
            for (var attempt = 0; ; attempt++)
            {
                var local = new List<(PlanLine P, string Key)>();
                RowPass(r, local, out var jc);
                if (attempt == 0 && linesBy.TryGetValue(r.Ikpu, out var ls))
                {
                    var qs = ls.Where(l => l.Q > 0).Select(l => l.Q).ToList();
                    var typQ = Median(qs);
                    var typP = Median(ls.Where(l => l.Q == 1 && l.Price > 0).Select(l => l.Price).ToList());
                    // tuzatiladigan nomzodlar: qizargan (oshgan) qatorlar + tovardan juda ko'p (xato) qatorlar
                    var cand = local.Where(x => !x.P.ForInvoice).Select(x => x.P.Line).Concat(ls.Where(l => Junk(l, r))).Distinct(ReferenceEqualityComparer.Instance as IEqualityComparer<SaleLine>).ToList();
                    var sus = cand.Where(l => Suspicious(l, typQ, typP)).ToList();
                    if (sus.Count > 0)
                    {
                        foreach (var l in sus)
                        {
                            var nl = l with { Q = 1 };
                            ls[ls.FindIndex(x => ReferenceEquals(x, l))] = nl;
                            plan.Fix[l] = nl; plan.Orig[nl] = l; plan.Guess.Add(nl);
                        }
                        continue;   // qayta hisoblanadi
                    }
                }
                problems.AddRange(local);
                junk += jc;
                break;
            }
        }

        plan.Junk = junk;
        var donors = tls.Values.ToList();
        foreach (var (p, key) in problems.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            plan.Lines.Add(p);
            var left = p.Excess;
            var kind = p.Line.Mk ? "m" : "u";
            var taken = new List<(Tl D, int I, double Q)>();
            if (p.Excess > BigLine)
            {
                // tez rad etish: eng katta 40 ta donorning qoldig'i ham yetmasa (xato kiritilgan katta miqdor) — qidirib o'tirilmaydi
                var caps = new List<double>();
                foreach (var d in donors) if (d.Ikpu != p.Line.Ikpu && kinds.GetValueOrDefault(d.Ikpu, "u") == kind) { var cp = d.Cap(key); if (cp >= 0.0005) caps.Add(cp); }
                if (caps.OrderByDescending(x => x).Take(40).Sum() + IkpuLimit.Tol < p.Excess) continue;
            }
            for (var step = 0; step < 40 && left > IkpuLimit.Tol; step++)
            {
                Tl? best = null; double bestCap = 0; var bestPref = -1; var bestSame = false; var bestFits = false;
                foreach (var d in donors)
                {
                    if (d.Ikpu == p.Line.Ikpu) continue;
                    // markirovkali IKPU faqat markirovka bilan sotiladi: markirovkali qator — faqat markirovkali IKPU ga, markirovkasiz — markirovkasizga
                    if (kinds.GetValueOrDefault(d.Ikpu, "u") != kind) continue;
                    var cap = d.Cap(key);
                    if (cap < 0.0005) continue;
                    var fits = cap + Eps >= left;
                    var pref = Common(d.Ikpu, p.Line.Ikpu);
                    var same = kinds.GetValueOrDefault(d.Ikpu, "u") == kind;
                    // avval to'liq sig'adiganlar, keyin kodi o'xshashroq, keyin turi (markirovka) mos, keyin qoldig'i ko'prog'i
                    var better = best is null || (fits, pref, same, cap).CompareTo((bestFits, bestPref, bestSame, bestCap)) > 0;
                    if (better) { best = d; bestCap = cap; bestPref = pref; bestSame = same; bestFits = fits; }
                }
                if (best is null) break;
                var q = Math.Floor(Math.Min(left, bestCap) * 1000 + 1e-6) / 1000;   // pastga yaxlitlanadi: qoldiqdan oshib ketmasin
                if (q <= 0) break;
                taken.Add((best, best.Take(key, q), q));
                p.Pieces.Add(new PlanPiece(best.Ikpu, q, bestPref, bestSame));
                left = Math.Round(left - q, 3);
            }
            // Katta (odatda xato kiritilgan) miqdorlar to'liq joylanmasa — umuman tegilmaydi: boshqa cheklar uchun qoldiq saqlansin
            if (p.Excess > BigLine && left > IkpuLimit.Tol)
            {
                for (var t = taken.Count - 1; t >= 0; t--) taken[t].D.Undo(taken[t].I, taken[t].Q);
                p.Pieces.Clear();
                continue;
            }
            foreach (var pc in p.Pieces)
            {
                plan.Used[pc.Donor] = Math.Round(plan.Used.GetValueOrDefault(pc.Donor) + pc.Q, 3);
                var mk = (pc.Donor, p.Line.M);
                plan.UsedByMonth[mk] = Math.Round(plan.UsedByMonth.GetValueOrDefault(mk) + pc.Q, 3);
            }
        }
        return plan;
    }

    /// <summary>
    /// Rejani chek qatorlariga qo'llaydi: qizargan chek qatoridan tavsiya etilgan miqdor olib, tavsiya IKPU li alohida qator qilinadi
    /// (sana, FM, chek № o'zgarmaydi). Natija bilan jadval qayta hisoblanadi — qizarmagan holat ko'rinadi.
    /// </summary>
    /// <summary>Chekdagi «Нархи» — qatorning jami summasi: bo'lingan qismga miqdoriga mutanosib (jami summa o'zgarmaydi).</summary>
    static double Part(SaleLine l, double q) => l.Q > 0 ? Math.Round(l.Price * q / l.Q, 2) : l.Price;

    public static SalesData Apply(IkpuResult res, SalesData sales, out double total, out double placed, out double cut, out int junk, out int fixedQty)
    {
        var plan = Build(res, sales);
        junk = plan.Junk;
        fixedQty = plan.Fix.Count(f => string.CompareOrdinal(f.Value.M, res.P1) >= 0 && string.CompareOrdinal(f.Value.M, res.P2) <= 0);
        var names = res.Rows.ToDictionary(r => r.Ikpu, r => r.Name, StringComparer.Ordinal);
        total = Math.Round(plan.Lines.Sum(l => l.Excess), 3);
        placed = Math.Round(plan.Lines.Sum(l => l.Pieces.Sum(p => p.Q)), 3);
        // Chek summasi o'zgarmaydi: faqat IKPU va miqdor bo'linadi. Mos IKPU topilmagan qism asl IKPU da qoladi (cut — shu qism).
        var moved = new Dictionary<SaleLine, (List<PlanPiece> Pieces, double Cut)>(ReferenceEqualityComparer.Instance);
        cut = 0;
        foreach (var pl in plan.Lines)
        {
            cut += pl.Unplaced;
            if (pl.Pieces.Count == 0) continue;
            if (!moved.TryGetValue(pl.Line, out var m)) m = ([], 0);
            m.Pieces.AddRange(pl.Pieces);
            moved[pl.Line] = (m.Pieces, 0);
        }
        cut = Math.Round(cut, 3);
        var lines = new List<SaleLine>(sales.Lines.Count + moved.Count);
        foreach (var l0 in sales.Lines)
        {
            var l = plan.Fix.TryGetValue(l0, out var fl) ? fl : l0;
            if (!moved.TryGetValue(l, out var m)) { lines.Add(l); continue; }
            var rest = Math.Round(l.Q - m.Pieces.Sum(p => p.Q) - m.Cut, 3);
            if (rest > 0.0005) lines.Add(l with { Q = rest, Price = Part(l, rest) });
            foreach (var p in m.Pieces) lines.Add(l with { Ikpu = p.Donor, Q = p.Q, Price = Part(l, p.Q), Name = names.GetValueOrDefault(p.Donor, l.Name) });
        }
        return sales with { Lines = lines };
    }

    /// <summary>Ekranda ko'rsatish uchun: xulosa, almashtirish qatorlari va sotilmagan IKPU lar.</summary>
    public static object View(IkpuResult res, SalesData sales)
    {
        var plan = Build(res, sales);
        var names = res.Rows.ToDictionary(r => r.Ikpu, r => r.Name, StringComparer.Ordinal);
        var placed = plan.Lines.Sum(l => l.Pieces.Sum(p => p.Q));
        var total = plan.Lines.Sum(l => l.Excess);
        var lines = plan.Lines.Select(pl => new
        {
            d = pl.Line.D, no = pl.Line.No, fm = pl.Line.Fm, ikpu = pl.Line.Ikpu, name = pl.Line.Name, q = pl.Line.Q, excess = pl.Excess, unplaced = pl.Unplaced,
            pieces = pl.Pieces.Select(p => new { ikpu = p.Donor, name = names.GetValueOrDefault(p.Donor, ""), q = p.Q, group = Group(p.Pref), same = p.SameKind }).ToList(),
        }).ToList();
        var left = res.Rows.Where(r => !r.Missing && r.Last > 0.0005).OrderByDescending(r => r.Last).Take(300).Select(r =>
        {
            var used = plan.Used.GetValueOrDefault(r.Ikpu);
            return new { ikpu = r.Ikpu, name = r.Name, from = IkpuLimit.DayTitle(r.From), last = r.Last, used, rest = Math.Round(r.Last - used, 3), never = r.TotS == 0 && r.PeriodS == 0 };
        }).ToList();
        return new { lines, left, total = Math.Round(total, 3), placed = Math.Round(placed, 3), used = plan.Used.Count };
    }

    public static byte[] Export(IkpuResult res, SalesData sales, string firm)
    {
        var plan = Build(res, sales);
        var names = res.Rows.ToDictionary(r => r.Ikpu, r => r.Name, StringComparer.Ordinal);
        var kinds = res.Rows.ToDictionary(r => r.Ikpu, r => r.Kind, StringComparer.Ordinal);
        var title = $"{(firm.Length > 0 ? firm + " · " : "")}{IkpuLimit.YmTitle(res.P1)} — {IkpuLimit.YmTitle(res.P2)}";
        var sheets = new List<XlsxSheet>();

        var placed = plan.Lines.Sum(l => l.Pieces.Sum(p => p.Q));
        var total = plan.Lines.Sum(l => l.Excess);
        var sum = new XlsxSheet("Xulosa");
        sum.Add(true, "IKPU almashtirish tavsiyasi — " + title);
        sum.Add(false);
        sum.Add(false, "Qizargan chek qatorlari (kirimdan ko'p yoki kirimsiz sotilgan)", plan.Lines.Count);
        sum.Add(false, "Shundan qizargan miqdor", Math.Round(total, 3));
        sum.Add(false, "Almashtirish tavsiya etilgan miqdor", Math.Round(placed, 3));
        sum.Add(false, "Mos IKPU topilmagan miqdor", Math.Round(total - placed, 3));
        sum.Add(false, "Tavsiya etilgan IKPU lar soni", plan.Used.Count);
        sum.Add(false);
        sum.Add(false, "Qoida: IKPU shu chek sanasi va vaqtidan oldin kirim qilingan bo'lishi, shu sanada qoldig'i yetarli va keyingi kunlarda ham qizarib ketmasligi kerak. Avval kodi o'xshash (bir guruh) IKPU, bo'lmasa boshqa guruhdan olinadi. Rejada tanlangan IKPU qoldig'i kamayib boradi.");
        sum.Widths.AddRange([62, 18]);
        sheets.Add(sum);

        var sh = new XlsxSheet("Almashtirish rejasi");
        sh.Add(true, ["Chek sanasi", "Chek №", "Fiskal modul", "Chek IKPU (qizargan)", "Tovar nomi (chek)", "Chek miqdori", "Qizargan miqdor",
            "Qo'yiladigan miqdor", "Tavsiya IKPU", "Tavsiya tovar nomi", "Moslik", "Markirovka (chek → tavsiya)", "Izoh"]);
        foreach (var pl in plan.Lines)
        {
            var l = pl.Line;
            var first = true;
            string Mk(string ik) => $"{(l.Mk ? "bor" : "yo'q")} → {(kinds.GetValueOrDefault(ik, "u") == "m" ? "bor" : "yo'q")}";
            foreach (var pc in pl.Pieces)
            {
                sh.Add(false, [l.D, l.No, l.Fm, l.Ikpu, l.Name, first ? l.Q : null, first ? pl.Excess : null, pc.Q, pc.Donor, names.GetValueOrDefault(pc.Donor, ""),
                    IkpuPlan.Group(pc.Pref), Mk(pc.Donor), pc.SameKind ? "" : "markirovka turi mos emas"]);
                first = false;
            }
            if (pl.Unplaced > 0.0005)
                sh.Add(false, [l.D, l.No, l.Fm, l.Ikpu, l.Name, first ? l.Q : null, first ? pl.Excess : null, pl.Unplaced, "", "", "", "", "Mos IKPU topilmadi (qoldiq yetmaydi)"]);
        }
        sh.Widths.AddRange([20, 9, 18, 20, 40, 11, 11, 12, 20, 40, 13, 18, 30]);
        sheets.Add(sh);

        var can = new XlsxSheet("Yana sotsa bo'ladi");
        can.Add(true, "IKPU bo'yicha har oyda yana qancha sotsa bo'ladi (kun hisobi bilan, rejadagi ishlatilgan qismi ayirilgan) — " + title);
        can.Add(false, "Katak: shu oyda sotsa bo'ladigan miqdor − shu oyda rejaga olinganlari.");
        can.Add(true, ["IKPU", "Tovar nomi", "Turi", "Birinchi kirim", "Oxirgi qoldiq", "Rejada ishlatiladi", .. res.MonthTitles]);
        foreach (var r in res.Rows.Where(r => !r.Missing))
        {
            var vals = res.Months.Select((m, i) => Math.Max(Math.Round(IkpuLimit.CanSell(r, i) - plan.UsedByMonth.GetValueOrDefault((r.Ikpu, m)), 3), 0)).ToList();
            if (vals.All(v => v <= Eps)) continue;
            can.Add(false, [r.Ikpu, r.Name, IkpuLimit.KindTitle(r.Kind), IkpuLimit.DayTitle(r.From), r.Last, plan.Used.GetValueOrDefault(r.Ikpu), .. vals.Select(v => (object?)v)]);
        }
        can.Widths.AddRange([20, 46, 14, 13, 13, 13, .. res.Months.Select(_ => 11.0)]);
        sheets.Add(can);

        var uns = new XlsxSheet("Sotilmagan IKPU");
        uns.Add(true, ["IKPU", "Tovar nomi", "Turi", "Birinchi kirim", "Jami kirim", "Davrda sotilgan", "Oxirgi qoldiq", "Rejada ishlatiladi", "Rejadan keyin qoldiq", "Holat"]);
        foreach (var r in res.Rows.Where(r => !r.Missing && r.Last > 0.0005).OrderByDescending(r => r.Last))
        {
            var used = plan.Used.GetValueOrDefault(r.Ikpu);
            uns.Add(false, [r.Ikpu, r.Name, IkpuLimit.KindTitle(r.Kind), IkpuLimit.DayTitle(r.From), r.TotK + r.Open, r.PeriodS, r.Last, used, Math.Round(r.Last - used, 3),
                r.TotS == 0 && r.PeriodS == 0 ? "Umuman sotilmagan" : "Qisman sotilgan"]);
        }
        uns.Widths.AddRange([20, 46, 14, 13, 12, 13, 13, 13, 15, 18]);
        sheets.Add(uns);

        return XlsxWriter.Write(sheets);
    }

    /// <summary>
    /// O'zgartirilishi kerak bo'lgan cheklar: qaysi chek qatori qanday miqdorga o'zgaradi (avval → keyin) va boshqa IKPU ga o'tgan qismlar.
    /// Chek summasi o'zgarmaydi: faqat IKPU va miqdor; «Нархи» miqdoriga mutanosib bo'linadi.
    /// </summary>
    public static byte[] ExportChanges(IkpuResult res, SalesData sales, string firm, string checksFolder = "", bool summary = true)
    {
        var plan = Build(res, sales);
        var names = res.Rows.ToDictionary(r => r.Ikpu, r => r.Name, StringComparer.Ordinal);
        var moved = new Dictionary<SaleLine, List<PlanPiece>>(ReferenceEqualityComparer.Instance);
        foreach (var pl in plan.Lines)
        {
            if (pl.Pieces.Count == 0) continue;
            if (!moved.TryGetValue(pl.Line, out var list)) moved[pl.Line] = list = [];
            list.AddRange(pl.Pieces);
        }
        var forInvoice = new HashSet<SaleLine>(plan.Lines.Where(x => x.ForInvoice && x.Pieces.Count > 0).Select(x => x.Line), ReferenceEqualityComparer.Instance);
        string Why(SaleLine l) => (plan.Guess.Contains(l) ? "Miqdor g'ayritabiiy ko'p (odatda 1 dona), kirimdan oshgan — 1 ga tuzatiladi" : plan.Orig.ContainsKey(l) ? "Miqdor narxga teng edi (xato) — 1 ga tuzatiladi" : "")
            + (plan.Orig.ContainsKey(l) && moved.ContainsKey(l) ? "; " : "")
            + (!moved.ContainsKey(l) ? "" : forInvoice.Contains(l) ? "Shu IKPU fakturada chiqib ketgan — tovar bo'shatiladi" : "Chekdagi miqdor tovar qoldig'idan oshgan");
        // o'zgaradigan qatorlar: boshqa IKPU ga o'tadiganlar + miqdori narxiga teng (1 ga tuzatiladigan) qatorlar
        var changedLines = moved.Keys.Concat(plan.Orig.Keys.Where(k => !moved.ContainsKey(k)))
            .OrderBy(l => IkpuLimit.DKey(l.D), StringComparer.Ordinal).ThenBy(l => l.No, StringComparer.Ordinal).ToList();
        double OrigQ(SaleLine l) => plan.Orig.TryGetValue(l, out var o) ? o.Q : l.Q;
        var title = $"{(firm.Length > 0 ? firm + " · " : "")}{IkpuLimit.YmTitle(res.P1)} — {IkpuLimit.YmTitle(res.P2)}";
        var sheets = new List<XlsxSheet>();

        var sh = new XlsxSheet("O'zgartirish ro'yxati");
        sh.Add(true, "Qaysi chek qatori qanday o'zgaradi — " + title);
        sh.Add(false, "Chek summasi o'zgarmaydi: faqat IKPU va miqdor. «Avval» — hozirgi chek, «Keyin» — to'g'rilangan holat. Bitta qator ikkiga bo'linsa, qoladigan qismi va boshqa IKPU ga o'tadigan qismi alohida qatorda.");
        sh.Add(true, ["Chek sanasi", "Chek №", "Fiskal modul", "Mahsulot nomi (chek)", "Avval IKPU", "Avval miqdor", "Avval narx (jami)",
            "Keyin IKPU", "Keyin miqdor", "Keyin narx (jami)", "Nima qilinadi", "Moslik", "Sababi"]);
        foreach (var l in changedLines)
        {
            var ps = moved.TryGetValue(l, out var pp) ? pp : [];
            var rest = Math.Round(l.Q - ps.Sum(p => p.Q), 3);
            var oq = OrigQ(l);
            var first = true;
            object?[] Row(string ik, double q, string act, string group) => [first ? l.D : "", first ? l.No : "", first ? l.Fm : "", first ? l.Name : "",
                first ? l.Ikpu : "", first ? oq : null, first ? l.Price : null, ik, q, Part(l, q), act, group, first ? Why(l) : ""];
            var pre = oq != l.Q ? $"Miqdor {oq} → {l.Q}; " : "";
            if (rest > 0.0005) { sh.Add(false, Row(l.Ikpu, rest, ps.Count == 0 ? $"Miqdor {oq} → {rest}" : $"{pre}{rest} qoladi (shu IKPU da)", "")); first = false; }
            else { sh.Add(false, Row("", 0, $"Chekdan butunlay chiqariladi ({oq} → 0)", "")); first = false; }
            foreach (var p in ps)
                sh.Add(false, Row(p.Donor, p.Q, $"{names.GetValueOrDefault(p.Donor, "")} — {p.Q} ta shu IKPU ga o'tadi", Group(p.Pref)));
        }
        sh.Widths.AddRange([20, 9, 18, 42, 20, 11, 14, 20, 11, 14, 54, 14, 40]);
        sheets.Add(sh);

        // Yuklab olingan chek faylidagi ko'rinishda (barcha ustunlar): faqat o'zgaradigan qatorlarning to'g'rilangan holati.
        // To'lov (naqd / karta) va chek jami summalari o'zgarmaydi — chek summasi o'zgarmagani uchun.
        var raw = IkpuLimit.LoadRawRows(checksFolder, changedLines.Select(l => l.Id).Where(x => x.Length > 0).ToHashSet(StringComparer.Ordinal));
        var header = raw.Values.FirstOrDefault()?.Header ?? ["Махсулот Идси", "СТИР/ЖИШШР", "ФМ рақами", "Чек санаси", "Чек рақами", "Маҳсулот номи", "Миқдори", "Нархи", "Чегирма суммаси",
            "Дисконт суммаси", "ҚҚС суммаси", "Жами нақд пул", "Жами банк карта", "Жами ҚҚС", "Маҳсулот коди", "Ўлчов бирлиги коди", "Штрих код", "Воситачи СТИРи (ЖИШШРи)", "Маркировка коди", "Чек тури"];
        object?[] MakeRow(SaleLine l, string id, double q, string ikpu, string mark)
        {
            var price = Part(l, q);
            if (!raw.TryGetValue(l.Id, out var rc))
            {
                var r = new object?[header.Length];
                void Put(int i, object? v) { if (i >= 0 && i < r.Length) r[i] = v; }
                Put(0, id); Put(2, l.Fm); Put(3, l.D); Put(4, l.No); Put(5, l.Name); Put(6, q); Put(7, price); Put(14, ikpu); Put(18, mark); Put(19, l.T);
                return r;
            }
            var row = (object?[])rc.Row.Clone();
            void Set(string k, object? v) { if (rc.Cols.TryGetValue(k, out var i) && i < row.Length) row[i] = v; }
            Set("id", id); Set("qty", q); Set("price", price); Set("ikpu", ikpu); Set("mark", mark);
            if (rc.VatCol >= 0 && rc.VatCol < row.Length && l.Price > 0 && double.TryParse(Convert.ToString(row[rc.VatCol], CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var v0))
                row[rc.VatCol] = Math.Round(v0 * price / l.Price, 2);
            return row;
        }
        var fx = new XlsxSheet("Лист1");
        fx.Add(false, [null, "Чеклар рўйхати"]);
        fx.Add(true, header);
        foreach (var l in changedLines)
        {
            var ps = moved.TryGetValue(l, out var pp) ? pp : [];
            var rest = Math.Round(l.Q - ps.Sum(p => p.Q), 3);
            var mk = l.Mc;
            if (rest > 0.0005) { fx.Add(false, MakeRow(l, l.Id, rest, l.Ikpu, mk)); mk = ""; }
            var n = 0;
            foreach (var p in ps) { n++; fx.Add(false, MakeRow(l, l.Id, p.Q, p.Donor, n == 1 ? mk : "")); }
        }
        fx.Widths.AddRange([36, 14, 18, 20, 9, 44, 10, 14, 10, 10, 12, 12, 12, 12, 20, 12, 14, 14, 40, 12]);
        // soliqqa yuklanadigan fayl — faqat «Лист1» (asl chek fayli ko'rinishida); avval→keyin ro'yxati alohida faylda
        return XlsxWriter.Write(summary ? sheets : [fx]);
    }
}
