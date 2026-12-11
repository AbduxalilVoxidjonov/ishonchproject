using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using IshonchDesktop.Models;

namespace IshonchDesktop.Crm;

/// <summary>Main Ishonch «Ишончномани юбориш» oynasidagi ma'lumot: Didox'da ishonchnoma (doctype 006) qoralamasi uchun.</summary>
public sealed record DovernostRequest(string SupplierTin, string SupplierName, string ContractNo, string ContractDate, decimal Amount, string Purpose);

/// <summary>Yaratilgan qoralama: Didox ID, ishonchnoma raqami va ogohlantirishlar (masalan, ishonchli shaxs topilmadi).</summary>
public sealed record DovernostResult(string DocId, string Number, string Date, string Expire, string Agent, string ContractNote);

public sealed partial class DidoxContracts
{
    /// <summary>
    /// Firma Didox'ida ishonchnoma QORALAMASI yaratadi (imzolanmaydi, yuborilmaydi): sana — bugun, muddat — oy oxiri,
    /// raqam — «kk/oo-N» (shu kundagi ketma-ketlik), shartnoma — Didox'dan raqam va sana bo'yicha topiladi,
    /// ishonchli shaxs — firma rahbari (Didox profilidan).
    /// </summary>
    public async Task<DovernostResult> CreateDovernostDraftAsync(string token, Firm firm, DovernostRequest r, DateTime today)
    {
        // 1) Shartnoma: raqam va sana bo'yicha (Didox ID va tomonlar rekvizitlari shundan)
        JsonObject? contract = null; string contractId = "", contractNote = "";
        var sellerTin = r.SupplierTin.Trim();
        try
        {
            var list = await CandidatesAsync(token, sellerTin);
            var no = r.ContractNo.Trim();
            var same = list.Where(x => string.Equals(Describe(x).number.Trim(), no, StringComparison.OrdinalIgnoreCase)).ToList();
            var hit = same.FirstOrDefault(x => Describe(x).date == r.ContractDate) ?? (same.Count == 1 ? same[0] : null);
            if (hit is not null)
            {
                contractId = Str(hit["doc_id"]);
                var j = await GetJsonAsync(token, $"/v1/documents/{contractId}?owner={Int(hit["owner"])}");
                contract = j?["data"]?["json"] as JsonObject;
            }
            else contractNote = $"Didox'da {sellerTin} bilan {r.ContractNo} • {r.ContractDate} shartnoma topilmadi — qoralamada shartnoma raqami va sanasi qo'lda yozilgan.";
        }
        catch (Exception e) when (e is InvalidOperationException or HttpRequestException)
        {
            contractNote = "Shartnomani Didox'dan o'qib bo'lmadi: " + e.Message;
        }

        // 2) Firma profili (Didox): rahbar (ishonchli shaxs) va o'z rekvizitlari; shu kundagi raqam ketma-ketligi
        var prefix = $"{today:dd}/{today:MM}-";
        var maxSeq = 0;
        var docs = await GetJsonAsync(token, "/v2/documents?page=1&limit=100&owner=1&doctype=006");
        foreach (var x in (docs?["data"] as JsonArray ?? new()).OfType<JsonObject>())
        {
            var name = Str(x["name"]).Trim();
            if (name.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(name[prefix.Length..], out var n)) maxSeq = Math.Max(maxSeq, n);
        }
        var seq = Math.Max(maxSeq, DovernostSeq.Last(firm.Tin, today)) + 1;
        var number = prefix + seq;

        // 3) Tomonlar: shartnomadagi rekvizitlar (bo'lmasa — oxirgi ishonchnoma yoki faqat nom va STIR)
        JsonNode? Side(string tin)
        {
            if (contract is null) return null;
            var sides = new List<JsonNode?> { contract["owner"], contract["seller"], contract["buyer"] };
            sides.AddRange(contract["clients"] as JsonArray ?? new());
            return sides.FirstOrDefault(s => s is not null && Str(s["tin"]) == tin);
        }
        var sellerSide = Side(sellerTin);
        var profile = await GetJsonAsync(token, "/v1/profile");
        var buyerSide = Side(firm.Tin) ?? (profile is null ? null : new JsonObject
        {
            ["name"] = Str(profile["name"]), ["address"] = Str(profile["address"]).Trim(), ["director"] = Str(profile["directorFullName"]),
            ["account"] = Str(profile["bankAccounts"]?[0]?["account"]), ["bankid"] = Str(profile["bankAccounts"]?[0]?["mfo"]),
        });
        JsonObject Party(JsonNode? s, string fallbackName) => new()
        {
            ["BranchCode"] = Str(s?["branchcode"]), ["BranchName"] = Str(s?["branchname"]),
            ["Name"] = Str(s?["name"]) is { Length: > 0 } nm ? nm.Trim() : fallbackName,
            ["Account"] = Str(s?["account"]), ["BankId"] = Str(s?["bankid"]),
            ["Address"] = Str(s?["address"]).Trim(),
            ["Director"] = Str(s?["director"]) is { Length: > 0 } d ? d : Str(s?["fio"]),
            ["Accountant"] = Str(s?["accountant"]),
        };

        // 4) Ishonchli shaxs — doim firma rahbari (Didox profilidagi F.I.Sh va JShShIR)
        var agent = new JsonObject
        {
            ["AgentTin"] = Str(profile?["directorPinfl"]), ["Fio"] = Str(profile?["directorFullName"]), ["JobTitle"] = "Direktor",
            ["Passport"] = new JsonObject { ["Number"] = "", ["IssuedBy"] = "", ["DateOfIssue"] = null },
        };

        var expire = new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
        var cDate = DateTime.TryParseExact(r.ContractDate, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var cd) ? cd.ToString("yyyy-MM-dd") : r.ContractDate;
        var cNo = contract is not null && Str(contract["contractdoc"]?["contractno"]) is { Length: > 0 } cn ? cn : r.ContractNo.Trim();
        var cDt = contract is not null && Str(contract["contractdoc"]?["contractdate"]) is { Length: > 0 } cdd ? cdd[..Math.Min(10, cdd.Length)] : cDate;
        var count = r.Amount == Math.Floor(r.Amount) ? ((long)r.Amount).ToString(CultureInfo.InvariantCulture) : r.Amount.ToString("0.##", CultureInfo.InvariantCulture);
        var body = new JsonObject
        {
            ["EmpowermentDoc"] = new JsonObject
            {
                ["EmpowermentNo"] = number,
                ["EmpowermentDateOfIssue"] = today.ToString("yyyy-MM-dd"),
                ["EmpowermentDateOfExpire"] = expire.ToString("yyyy-MM-dd"),
            },
            ["ContractDoc"] = new JsonObject { ["ContractNo"] = cNo, ["ContractDate"] = cDt },
            ["BuyerTin"] = firm.Tin,
            ["Buyer"] = Party(buyerSide, firm.Name),
            ["SellerTin"] = sellerTin,
            ["Seller"] = Party(sellerSide, r.SupplierName),
            ["Agent"] = agent,
            ["ProductList"] = new JsonObject
            {
                ["Products"] = new JsonArray(new JsonObject
                {
                    ["OrdNo"] = 1, ["CatalogCode"] = "", ["CatalogName"] = "",
                    ["Name"] = r.Purpose.Trim().Length > 0 ? r.Purpose.Trim() : "Tovarlar",
                    ["MeasureId"] = "25", ["Count"] = count,
                }),
                ["Tin"] = firm.Tin, ["HasExcise"] = false, ["HasVat"] = true,
            },
            ["isValid"] = true, ["fromweb"] = true,
        };
        if (contractId.Length > 0) body["ContractId"] = contractId;

        // 5) Yaratish: imzolanmaydi — Didox'da «Qoralama» bo'lib turadi
        using var req = new HttpRequestMessage(HttpMethod.Post, Api + "/v1/documents/006/create/uz")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("user-key", token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.AcceptLanguage.ParseAdd("uz");
        req.Headers.UserAgent.ParseAdd("Mozilla/5.0");
        using var resp = await Http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        if (resp.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            Drop(token);
            throw new InvalidOperationException("Didox sessiyasi eskirgan — tugmani qayta bosing.");
        }
        if (!resp.IsSuccessStatusCode)
        {
            Log.Write($"Didox ishonchnoma qoralamasi: HTTP {(int)resp.StatusCode}: {Short(text)}");
            throw new InvalidOperationException($"Didox ishonchnomani qabul qilmadi (HTTP {(int)resp.StatusCode}{(Short(text) is { Length: > 0 } t ? ": " + t : "")}).");
        }
        var res = JsonNode.Parse(text);
        var id = Str(res?["data"]?["_id"]) is { Length: > 0 } a ? a : Str(res?["_id"]);
        DovernostSeq.Set(firm.Tin, today, seq);
        Log.Write($"Didox ishonchnoma qoralamasi: {firm.Tin}, № {number}, shartnoma {cNo} • {cDt}, summa {count}, ID {id}");
        var agentName = Str(agent["Fio"]);
        return new DovernostResult(id, number, today.ToString("dd.MM.yyyy"), expire.ToString("dd.MM.yyyy"), agentName,
            Str(agent["AgentTin"]).Length == 0 ? "Didox profilida rahbar JShShIR topilmadi — qoralamada ishonchli shaxsni to'ldiring. " + contractNote : contractNote);
    }
}

/// <summary>Bugun yaratilgan ishonchnomalar tartib raqami (qoralamalar Didox ro'yxatida chiqmasligi mumkin — shuning uchun o'zimizda ham saqlanadi).</summary>
static class DovernostSeq
{
    static readonly object Lk = new();
    static string File => Path.Combine(Paths.AppData, "dovernost-raqam.json");

    static JsonObject Read()
    {
        try { return System.IO.File.Exists(File) ? JsonNode.Parse(System.IO.File.ReadAllText(File)) as JsonObject ?? new() : new(); }
        catch { return new(); }
    }

    static string Key(string tin, DateTime d) => $"{tin}|{d:yyyyMMdd}";

    public static int Last(string tin, DateTime d)
    {
        lock (Lk) return Read()[Key(tin, d)]?.GetValue<int>() ?? 0;
    }

    public static void Set(string tin, DateTime d, int seq)
    {
        lock (Lk)
        {
            var o = Read();
            // faqat so'nggi 7 kun saqlanadi
            foreach (var k in o.Select(p => p.Key).ToList())
                if (k.Split('|') is [_, var ds] && DateTime.TryParseExact(ds, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var kd) && (d - kd).TotalDays > 7) o.Remove(k);
            o[Key(tin, d)] = seq;
            try { System.IO.File.WriteAllText(File, o.ToJsonString()); } catch { /* yozib bo'lmadi */ }
        }
    }
}
