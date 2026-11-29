using System.Globalization;
using System.Text;
using IshonchCore.OneC;
using IshonchCore.Reports;

namespace IshonchCore.Import;

/// <summary>Ko'chirmadagi bitta to'lov.</summary>
public sealed record BankLine(
    string Number, DateOnly? Date, decimal Amount,
    string PayerAccount, string PayerInn, string PayerName,
    string ReceiverAccount, string ReceiverInn, string ReceiverName,
    string Purpose);

/// <param name="Account">Birinchi (asosiy) hisob raqami — sarlavha uchun.</param>
/// <param name="Accounts">Fayldagi barcha o'z hisob raqamlarimiz (bir faylda bir nechta bo'lishi mumkin).</param>
public sealed record BankStatement(string Account, IReadOnlyList<string> Accounts, DateOnly? From, DateOnly? To, IReadOnlyList<BankLine> Lines, string Encoding);

/// <summary>
/// 1C «Клиент банка» almashinuv fayli (<c>1CClientBankExchange</c>) — banklar 1C uchun beradigan standart matn format:
/// <c>Ключ=Значение</c> qatorlar, <c>СекцияДокумент=…</c> … <c>КонецДокумента</c>. Kodlash: Windows-1251 yoki DOS (866), ba'zan UTF-8.
/// </summary>
public static class BankStatementParser
{
    public const int MaxFileBytes = 20 * 1024 * 1024;

    public static BankStatement Parse(byte[] content)
    {
        if (content.Length == 0) throw new ReportException("Fayl bo'sh.");
        if (content.Length > MaxFileBytes) throw new ReportException("Fayl juda katta (20 MB dan ortiq).");
        var (text, enc) = Decode(content);
        if (!text.TrimStart('﻿', ' ', '\r', '\n').StartsWith("1CClientBankExchange", StringComparison.Ordinal))
            throw new ReportException("Bu 1C «Клиент банка» fayli emas (1CClientBankExchange bilan boshlanishi kerak). Bank-klientdan «1C ga eksport» qiling.");

        var accounts = new List<string>();
        DateOnly? from = null, to = null;
        var lines = new List<BankLine>();
        Dictionary<string, string>? doc = null;

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("СекцияДокумент", StringComparison.Ordinal)) { doc = new(StringComparer.Ordinal); continue; }
            if (line.StartsWith("КонецДокумента", StringComparison.Ordinal))
            {
                if (doc is not null) lines.Add(ToLine(doc));
                doc = null;
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (doc is not null) { doc[key] = value; continue; }
            switch (key)
            {
                // Har bir hisob uchun alohida «РасчСчет=» (СекцияРасчСчет ichida ham) — hammasi yig'iladi
                case "РасчСчет": if (value.Length > 0 && !accounts.Contains(value)) accounts.Add(value); break;
                case "ДатаНачала": from = ParseDate(value); break;
                case "ДатаКонца": to = ParseDate(value); break;
            }
        }
        if (lines.Count == 0) throw new ReportException("Faylda to'lov hujjatlari (СекцияДокумент) topilmadi.");
        return new BankStatement(accounts.FirstOrDefault() ?? "", accounts, from, to, lines, enc);
    }

    static BankLine ToLine(Dictionary<string, string> d)
    {
        string G(params string[] keys) { foreach (var k in keys) if (d.TryGetValue(k, out var v) && v.Length > 0) return v; return ""; }
        var amount = decimal.TryParse(G("Сумма").Replace(" ", "").Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var a) ? a : 0m;
        return new BankLine(
            G("Номер"), ParseDate(G("Дата")), amount,
            G("ПлательщикСчет", "ПлательщикРасчСчет"), G("ПлательщикИНН"), G("Плательщик1", "Плательщик"),
            G("ПолучательСчет", "ПолучательРасчСчет"), G("ПолучательИНН"), G("Получатель1", "Получатель"),
            G("НазначениеПлатежа"));
    }

    static DateOnly? ParseDate(string s) =>
        DateOnly.TryParseExact(s.Trim(), ["dd.MM.yyyy", "dd.MM.yy", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    static (string Text, string Encoding) Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), "UTF-8");
        try
        {
            var utf8 = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            return (utf8, "UTF-8");
        }
        catch (DecoderFallbackException)
        {
            // Windows-1251 (odatiy) yoki DOS-866 — sarlavhadagi «Кодировка=» bo'yicha
        }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var win = Encoding.GetEncoding(1251).GetString(bytes);
        if (win.Contains("Кодировка=DOS", StringComparison.OrdinalIgnoreCase))
            return (Encoding.GetEncoding(866).GetString(bytes), "DOS-866");
        return (win, "Windows-1251");
    }
}

/// <summary>Ko'chirmani 1C bilan solishtirib, import oldidan ko'rib chiqish jadvali (1C ga hech narsa yozilmaydi).</summary>
public sealed class BankImportPreview(ODataClient client)
{
    /// <summary>Kontragentlar ma'lumotnomasi: INN → (nom, Ref_Key). INN maydoni nomi konfiguratsiyaga qarab topiladi.</summary>
    public async Task<Dictionary<string, (string Name, string Key)>> PartiesByInnAsync(CancellationToken ct = default) =>
        await PartiesByInn(client, ct);

    internal static async Task<Dictionary<string, (string Name, string Key)>> PartiesByInn(ODataClient client, CancellationToken ct)
    {
        var map = new Dictionary<string, (string Name, string Key)>(StringComparer.Ordinal);
        foreach (var p in await PartiesAll(client, ct))
            if (p.Inn.Length > 0) map.TryAdd(p.Inn, (p.Name, p.Key));
        return map;
    }

    /// <summary>Barcha kontragentlar (o'chirishga belgilanganlarsiz): nom, INN, kalit.</summary>
    internal static async Task<List<(string Name, string Inn, string Key)>> PartiesAll(ODataClient client, CancellationToken ct)
    {
        IReadOnlyList<ODataRow> rows;
        try { rows = await client.QueryAsync("Catalog_Контрагенты", top: 0, select: "Ref_Key,Description,ИНН", ct: ct); }
        catch (OneCException e) when (e.StatusCode is 400 or 404 or 500)
        {
            // «ИНН» maydoni boshqacha nomlangan bo'lishi mumkin — hammasini olib qidiramiz
            rows = await client.QueryAsync("Catalog_Контрагенты", top: 0, ct: ct);
        }
        var list = new List<(string Name, string Inn, string Key)>();
        foreach (var r in rows)
        {
            if (r.Fields.TryGetValue("DeletionMark", out var del) && del.ValueKind == System.Text.Json.JsonValueKind.True) continue;
            var innField = r.Fields.Keys.FirstOrDefault(k => k is "ИНН" or "INN" || k.StartsWith("ИНН", StringComparison.Ordinal));
            list.Add((r.Get("Description"), innField is null ? "" : r.Get(innField).Trim(), r.Get("Ref_Key")));
        }
        return list;
    }

    /// <summary>Kirim: pul bizning hisobga tushgan (yoki hisob raqami yo'q bo'lsa — qabul qiluvchi INN biz).</summary>
    internal static bool IsIncoming(BankStatement st, BankLine l, string ourInn) =>
        st.Accounts.Count > 0 ? st.Accounts.Contains(l.ReceiverAccount) : ourInn.Length > 0 && l.ReceiverInn == ourInn;

    /// <summary>
    /// To'lovdagi «bizning tomon» INN i bazadagi firma INN idan farq qilsa — o'sha INN (fayl boshqa firmaniki bo'lishi mumkin);
    /// farq yo'q yoki aniqlab bo'lmasa — null.
    /// </summary>
    internal static string? ForeignInn(BankLine l, bool incoming, string ourInn)
    {
        var mine = (incoming ? l.ReceiverInn : l.PayerInn).Trim();
        var our = (ourInn ?? "").Trim();
        return mine.Length > 0 && our.Length > 0 && mine != our ? mine : null;
    }

    /// <summary>To'lovdagi o'z hisobimiz: kirimda — qabul qiluvchi hisobi, chiqimda — to'lovchi hisobi.</summary>
    internal static string OurAccount(BankStatement st, BankLine l, bool incoming)
    {
        var acc = incoming ? l.ReceiverAccount : l.PayerAccount;
        return acc.Length > 0 ? acc : st.Accounts.Count == 1 ? st.Accounts[0] : "";
    }

    /// <summary>INN bo'yicha topilmadi: nom bo'yicha taklif (avtomatik bog'lanmaydi — buxgalter 1C da INN ni to'g'rilaydi).</summary>
    static string Suggest(string name, string inn, List<(string Name, string Inn, string Key)> all)
    {
        var best = NameMatch.Best(name, all, p => p.Name);
        if (best is not { } b) return "Yo'q — yangi kontragent";
        var innText = b.Item.Inn.Length > 0 ? $"INN {b.Item.Inn}" : "INN kiritilmagan";
        return b.Exact
            ? $"INN bo'yicha yo'q; nomi bo'yicha bor: «{b.Item.Name}» ({innText}) — 1C da INN ni tekshiring"
            : $"Yo'q; o'xshash: «{b.Item.Name}» ({innText}, {b.Score:P0})";
    }

    public async Task<ReportTable> BuildAsync(BankStatement st, string ourInn, CancellationToken ct = default)
    {
        var all = await PartiesAll(client, ct);
        var parties = new Dictionary<string, (string Name, string Key)>(StringComparer.Ordinal);
        foreach (var p in all) if (p.Inn.Length > 0) parties.TryAdd(p.Inn, (p.Name, p.Key));
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        int incoming = 0, outgoing = 0, missing = 0, foreign = 0;
        var foreignInns = new HashSet<string>();
        decimal sumIn = 0, sumOut = 0;
        for (var index = 0; index < st.Lines.Count; index++)
        {
            var l = st.Lines[index];
            var isIn = IsIncoming(st, l, ourInn);
            var (inn, name) = isIn ? (l.PayerInn, l.PayerName) : (l.ReceiverInn, l.ReceiverName);
            var found = inn.Length > 0 && parties.TryGetValue(inn, out var p) ? p.Name : null;
            var other = ForeignInn(l, isIn, ourInn);
            if (other is not null) { foreign++; foreignInns.Add(other); }
            if (found is null) missing++;
            if (isIn) { incoming++; sumIn += l.Amount; } else { outgoing++; sumOut += l.Amount; }
            var row = new Dictionary<string, object?>
            {
                ["date"] = l.Date?.ToString("yyyy-MM-dd") ?? "", ["number"] = l.Number, ["dir"] = isIn ? "Kirim" : "Chiqim",
                ["in"] = isIn ? l.Amount : 0m, ["out"] = isIn ? 0m : l.Amount,
                ["party"] = found ?? name, ["inn"] = inn,
                ["match"] = other is not null ? $"Boshqa firma (INN {other})" : found is not null ? "Topildi" : Suggest(name, inn, all),
                ["purpose"] = l.Purpose,
                ["_line"] = index,
                ["_ready"] = found is not null && other is null,
            };
            if (found is null || other is not null) row[ReportTable.ToneKey] = "warn";
            rows.Add(row);
        }
        var notes = new List<string>();
        if (foreign > 0)
            notes.Add($"DIQQAT: {foreign} ta to'lovda bizning tomon INN i ({string.Join(", ", foreignInns)}) bu bazaning firmasi INN idan ({ourInn}) farq qiladi — " +
                      "ko'chirma boshqa firmaniki bo'lishi mumkin. Bunday to'lovlar 1C ga yozilmaydi.");
        notes.AddRange(new[]
        {
            $"{st.Lines.Count} ta to'lov: {incoming} kirim, {outgoing} chiqim. Kodlash: {st.Encoding}.",
            missing > 0 ? $"{missing} ta to'lovning kontragenti 1C da INN bo'yicha topilmadi (sariq qatorlar)." : "Barcha kontragentlar 1C da topildi.",
            "Bu oldindan ko'rish: 1C ga hali hech narsa yozilmadi. «1C da qoralama yaratish» — kontragenti topilganlar uchun o'tkazilmagan hujjatlar.",
        });
        if (st.Account.Length == 0) notes.Add("Faylda hisob raqami (РасчСчет) yo'q — yo'nalish firma INN i bo'yicha aniqlandi.");
        return new ReportTable("Bank ko'chirmasi — import oldidan",
            $"{(st.Accounts.Count > 1 ? "Hisoblar " + string.Join(", ", st.Accounts) : "Hisob " + st.Account)} · {st.From:dd.MM.yyyy} — {st.To:dd.MM.yyyy}",
        [
            new("date", "Sana", ColumnKind.Date), new("number", "№"), new("dir", "Yo'nalish"),
            new("in", "Kirim", ColumnKind.Money), new("out", "Chiqim", ColumnKind.Money),
            new("party", "Kontragent"), new("inn", "INN"), new("match", "1C da"), new("purpose", "To'lov maqsadi"),
        ], rows,
        new Dictionary<string, object?> { ["date"] = "Jami", ["number"] = "", ["dir"] = "", ["in"] = sumIn, ["out"] = sumOut, ["party"] = "", ["inn"] = "", ["match"] = "", ["purpose"] = "" },
        notes);
    }
}
