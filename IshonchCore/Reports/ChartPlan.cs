using System.Text.RegularExpressions;

namespace IshonchCore.Reports;

/// <summary>Hisoblar rejasi uslubi: O'zbekiston BHMS (NSBU, 4 xonali: 5010, 4010, 6010) yoki rus uslubi (50, 51, 60.01, 62).</summary>
public enum ChartStyle { Nsbu, Russian }

/// <summary>
/// Hisobotlar va tekshiruvlar uchun hisob guruhlari (kod prefikslari) — bazaning hisoblar rejasiga qarab.
/// Bazadagi hisob kodlaridan avtomatik aniqlanadi (<see cref="Detect"/>).
/// </summary>
public sealed record ChartPlan(
    ChartStyle Style,
    IReadOnlyList<string> Cash,
    IReadOnlyList<string> Bank,
    IReadOnlyList<string> Receivables,
    IReadOnlyList<string> Payables,
    IReadOnlyList<string> Goods,
    IReadOnlyList<string> Accountable,
    IReadOnlyList<string> TaxPayable,
    IReadOnlyList<string> FixedAssets)
{
    /// <summary>Kontragentlar bilan hisob-kitob hisoblari (debitor + kreditor).</summary>
    public IReadOnlyList<string> Debts => [.. Receivables, .. Payables];

    public IReadOnlyList<string> Money => [.. Cash, .. Bank];

    public string Title => Style == ChartStyle.Nsbu ? "BHMS (O'zbekiston, 4 xonali)" : "rus uslubidagi (50, 51, 60, 62)";

    /// <summary>BHMS 21: kassa 50xx, bank 51xx/52xx/55xx, xaridorlar 4010 va berilgan avanslar 4310, yetkazib beruvchilar 6010 va olingan avanslar 6310.</summary>
    public static readonly ChartPlan Nsbu = new(ChartStyle.Nsbu,
        Cash: ["50"], Bank: ["51", "52", "55"],
        Receivables: ["4010", "4310"], Payables: ["6010", "6310"],
        Goods: ["10", "28", "29"], Accountable: ["4220"], TaxPayable: ["64"], FixedAssets: ["01"]);

    /// <summary>Rus uslubi: kassa 50, bank 51/52/55/57, 60 yetkazib beruvchilar, 62 xaridorlar, 76 boshqalar.</summary>
    public static readonly ChartPlan Russian = new(ChartStyle.Russian,
        Cash: ["50"], Bank: ["51", "52", "55", "57"],
        Receivables: ["62"], Payables: ["60", "76"],
        Goods: ["10", "41", "43"], Accountable: ["71"], TaxPayable: ["68"], FixedAssets: ["01"]);

    static readonly Regex FourDigits = new(@"^\d{4}$", RegexOptions.Compiled);
    static readonly Regex Russian2 = new(@"^\d{2}(\.\d{1,2})*$", RegexOptions.Compiled);

    /// <summary>
    /// Kodlar bo'yicha uslubni aniqlaydi: 4 xonali (5010, 6010) ko'p bo'lsa — BHMS; «50», «60.01» kabi ko'p bo'lsa — rus uslubi.
    /// Aniqlab bo'lmasa (kod yo'q) — BHMS (O'zbekistondagi bazalarning aksariyati).
    /// </summary>
    public static ChartPlan Detect(IEnumerable<string> codes)
    {
        int nsbu = 0, russian = 0;
        foreach (var raw in codes)
        {
            var c = (raw ?? "").Trim();
            if (FourDigits.IsMatch(c)) nsbu++;
            else if (Russian2.IsMatch(c)) russian++;
        }
        return russian > nsbu ? Russian : Nsbu;
    }

    public static bool Matches(string code, IReadOnlyList<string> prefixes) => prefixes.Any(p => code.StartsWith(p, StringComparison.Ordinal));
}
