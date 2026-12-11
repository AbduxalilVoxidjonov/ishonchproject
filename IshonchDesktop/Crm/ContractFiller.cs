using System.Text.Json;
using System.Text.Json.Nodes;
using IshonchDesktop.Models;
using IshonchDesktop.UI;
using Microsoft.Web.WebView2.Core;

namespace IshonchDesktop.Crm;

/// <summary>
/// Ishonch CRM sahifasiga «Didox'dan to'ldirish» tugmasini ulaydi (crm.js). Tugma bosilganda firma Didox'idan
/// hamkor STIRi bo'yicha eng yangi shartnoma olinadi va oyna maydonlari to'ldiriladi. «Яратиш» bosilmaydi.
/// </summary>
public static class ContractFiller
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>CRM firmasi uchun E-IMZO kalitini tanlash oynasi (nom, taxminiy STIR, kalitlar) — UI dan beriladi.</summary>
    static Func<string, string, IReadOnlyList<EImzoCert>, Task<EImzoCert?>>? CrmKeyPicker;

    /// <summary>
    /// CRM'dagi firma: avval shu nom uchun eslab qolingan STIR; bo'lmasa — E-IMZO kalitlari (C:\DSKEYS, fleshka) ro'yxati
    /// chiqadi, firmaning kaliti oldindan belgilangan bo'ladi, STIR tanlangan kalitdan olinadi va eslab qolinadi.
    /// null — foydalanuvchi bekor qildi yoki firma aniqlanmadi (holat sahifaga yozilgan).
    /// </summary>
    static async Task<(DidoxContracts.Firm firm, EImzoCert? cert, bool remembered)?> ResolveFirmAsync(CoreWebView2 core, string crmName, IEnumerable<BaseEntry> bases)
    {
        var found = DidoxContracts.FindFirm(crmName, bases);
        string NameOf(string tin) => found.FirstOrDefault(f => f.Tin == tin)?.Name ?? bases.FirstOrDefault(b => b.Inn.Trim() == tin)?.Firm ?? crmName;
        if (DidoxContracts.RememberedTin(crmName) is { } tin)
            return (new DidoxContracts.Firm(tin, NameOf(tin)), null, true);
        Status(core, "E-IMZO kalitlari o'qilmoqda…");
        List<EImzoCert> certs;
        try { certs = await EImzoClient.ListAsync(); }
        catch (EImzoException e)
        {
            // E-IMZO ishlamayapti: 1C bazalari ro'yxatidan topilgan bo'lsa — eski yo'l (kalit kirishda so'raladi)
            if (found.Count == 1) return (found[0], null, false);
            Status(core, e.Message, "err", true);
            return null;
        }
        if (certs.Count == 0)
        {
            Status(core, @"E-IMZO'da birorta ham ERI kalit topilmadi — firma kaliti (.pfx) C:\DSKEYS papkasida yoki ulangan fleshkada bo'lishi kerak.", "err", true);
            return null;
        }
        var guess = DidoxContracts.GuessTin(crmName, certs, found, DateTime.Now);
        Status(core, $"«{crmName}» uchun ERI kalitni tanlang…");
        var cert = CrmKeyPicker is null ? null : await CrmKeyPicker(crmName, guess, DidoxContracts.OrderForPicker(guess, certs, DateTime.Now));
        if (cert is null) { Status(core, "ERI kalit tanlanmadi. «Didox'dan to'ldirish» ni qayta bosing.", "err", true); return null; }
        // Firma kaliti — STIR kalitdan; jismoniy shaxs (rahbar) kaliti — firma STIRi 1C bazalaridan yoki taxmindan
        var firmTin = cert.OrgTin.Length > 0 ? cert.OrgTin : guess;
        if (firmTin.Length == 0)
        {
            Status(core, $"«{cert.Title}» — jismoniy shaxs kaliti, unda firma STIRi yo'q. Firmaning o'z kalitini tanlang.", "err", true);
            return null;
        }
        DidoxContracts.RememberTin(crmName, firmTin);
        Log.Write($"CRM shartnoma: «{crmName}» -> {firmTin} (kalitdan tanlandi)");
        return (new DidoxContracts.Firm(firmTin, cert.OrgTin.Length > 0 && cert.Org.Length > 0 ? cert.Org : NameOf(firmTin)), cert, false);
    }

    public static async Task AttachAsync(WebTab tab, Func<IEnumerable<BaseEntry>> bases)
    {
        var core = tab.Core;
        if (core is null) return;
        // Login/parolni brauzerning o'zi taklif qilib saqlaydi (keyingi safar o'zi to'ldiradi). Ishonch parolni ko'rmaydi.
        core.Settings.IsPasswordAutosaveEnabled = true;
        core.Settings.IsGeneralAutofillEnabled = true;
        using (var s = typeof(ContractFiller).Assembly.GetManifestResourceStream("crm/crm.js")!)
        using (var r = new StreamReader(s))
            await core.AddScriptToExecuteOnDocumentCreatedAsync(await r.ReadToEndAsync());
        // Бухгалтерия arizalari kuzatuvi: holat o'zgarsa Windows bildirishnomasi, tab nomida son, sahifa tepasida ro'yxat
        // Didox'ga firmaning ERI kaliti bilan kiriladi (E-IMZO). Kalit o'zi topilmasa — ro'yxatdan tanlash oynasi
        DidoxContracts.KeyPicker = (firm, certs) => EImzoKeyForm.PickAsync(tab.FindForm(), firm, certs);
        CrmKeyPicker = (name, tin, certs) => EImzoKeyForm.PickForCrmAsync(tab.FindForm(), name, tin, certs);
        var watcher = new CrmWatcher(tab);
        watcher.UnseenChanged += n =>
        {
            if (tab.Parent is TabPage page)
            {
                page.Text = n > 0 ? $"Main Ishonch ({n})" : "Main Ishonch";
                page.Parent?.Invalidate();
            }
        };
        tab.Disposed += (_, _) => watcher.Dispose();
        watcher.Refresh(); // oldingi ishga tushishdan qolgan xabarlar (holati o'zgarmaganlari qizil ramkada qoladi)
        core.NavigationCompleted += (_, _) => watcher.Post();
        core.WebMessageReceived += (_, e) =>
        {
            try
            {
                var kind = JsonNode.Parse(e.WebMessageAsJson)?["kind"]?.ToString();
                if (kind == "crmSeen") watcher.MarkSeen();
                else if (kind == "crmCheckNow") _ = watcher.CheckAsync();
                else if (kind == "crmReady") watcher.Post();
            }
            catch { /* boshqa xabar */ }
        };
        core.WebMessageReceived += async (_, e) =>
        {
            Req? req;
            try { req = JsonSerializer.Deserialize<Req>(e.WebMessageAsJson, Json); } catch { return; }
            if (req?.Kind == "crmDovernost") await DovernostAsync(core, e.WebMessageAsJson, bases());
            else if (req?.Kind == "crmFill") await HandleAsync(core, req, bases());
            else if (req?.Kind == "crmPick") await PickAsync(core, req);
            else if (req?.Kind == "crmPreview") await PreviewAsync(core, req, tab);
            else if (req?.Kind == "crmClick")
            {
                // Sahifa so'ragan nuqtaga haqiqiy sichqoncha bosishi (bank ro'yxati oddiy JS bosishini qabul qilmaydi)
                // Bosishdan oldin sahifadan so'raladi: nuqtada hali o'sha element turibdimi (oyna ochilib qolgan bo'lsa bosilmaydi —
                // aks holda bosish oyna tashqarisiga tushib «Шартнома яратиш» ni yopib yuboradi)
                var ok = false;
                try
                {
                    var ask = FormattableString.Invariant($"!!(window.__ishCrmClickOk && window.__ishCrmClickOk({req.Id}, {req.X}, {req.Y}))");
                    ok = await Marking.CdpInput.ClickAsync(core, req.X, req.Y, 1, async () => await core.ExecuteScriptAsync(ask) == "true");
                    if (!ok) Log.Write("CRM bosish bekor qilindi: nuqta tasdiqlanmadi (element o'zgargan, ro'yxat siljigan yoki masshtab mos kelmadi)");
                }
                catch (Exception ex) { Log.Error("CRM bosish", ex); }
                Post(core, new { kind = "crmClicked", id = req.Id, ok });
            }
            else if (req?.Kind == "crmDiag") Log.Write("CRM sahifa: " + req.Text);
        };
    }

    sealed record Req(string Kind, string Inn, string Firm, string Account, string? DocId = null, int Id = 0, double X = 0, double Y = 0, bool Force = false, string? Key = null,
        string? Text = null, bool Marks = false);

    /// <summary>Joriy so'rov qaysi oyna (hamkor STIRi + firma hisobi) uchun: javoblarga qo'shiladi, sahifa boshqa oynanikini tashlab yuboradi.</summary>
    static readonly AsyncLocal<string?> CurrentKey = new();

    /// <summary>Hamkorda bir nechta shartnoma bo'lsa: ro'yxat sahifaga yuboriladi, tanlangach shu yerdan olinadi (docId -> firma, token, hujjat).</summary>
    sealed record Pending(DidoxContracts.Firm Firm, string? Token, JsonObject Item, int Total, bool Force = false, bool AmbiguousFirm = false);
    static readonly Dictionary<string, Pending> Choices = new();

    static void Post(CoreWebView2 core, object msg)
    {
        try
        {
            var node = JsonSerializer.SerializeToNode(msg, Json)!.AsObject();
            if (CurrentKey.Value is { } k && !node.ContainsKey("key")) node["key"] = k;
            core.PostWebMessageAsJson(node.ToJsonString());
        }
        catch { /* sahifa yopilgan */ }
    }

    sealed record DovReq(string Firm, string SupplierName, string SupplierTin, string ContractNo, string ContractDate, decimal Amount, string Purpose);

    static void DovStatus(CoreWebView2 core, string text, string level = "", bool done = false, string number = "") =>
        Post(core, new { kind = "crmDovStatus", text, level, done, number });

    /// <summary>
    /// «Ишончномани юбориш» oynasidagi ma'lumot bo'yicha firma Didox'ida ishonchnoma QORALAMASI yaratiladi (imzolanmaydi, yuborilmaydi).
    /// Didox'ga firma login/paroli bilan (saqlangan bo'lsa), bo'lmasa ERI kalit bilan kiriladi.
    /// </summary>
    static async Task DovernostAsync(CoreWebView2 core, string json, IEnumerable<BaseEntry> bases)
    {
        DovReq? r;
        try { r = JsonSerializer.Deserialize<DovReq>(json, Json); } catch { r = null; }
        if (r is null || r.SupplierTin.Trim().Length == 0 || r.Firm.Trim().Length == 0)
        {
            DovStatus(core, "Oynadan firma yoki ta'minotchi STIRi o'qilmadi.", "err", true);
            return;
        }
        Log.Write($"CRM ishonchnoma: firma «{r.Firm}», ta'minotchi {r.SupplierTin}, shartnoma {r.ContractNo} • {r.ContractDate}, summa {r.Amount}");
        try
        {
            // Firma nomi bo'yicha: «Didoxdan reestr» ro'yxatidagi va 1C bazalaridagi firmalar; topilsa kalit tanlash oynasi chiqmaydi
            var known = IshonchDesktop.Didox.DidoxReestrSettings.Load().Firms.Where(f => f.Tin.Length > 0).Select(f => new DidoxContracts.Firm(f.Tin, f.Name)).ToList();
            known.AddRange(bases.Where(b => b.Inn.Trim().Length > 0).Select(b => new DidoxContracts.Firm(b.Inn.Trim(), b.Firm)));
            var hits = DidoxContracts.FindFirm(r.Firm, known);
            (DidoxContracts.Firm firm, EImzoCert? cert, bool remembered)? resolved;
            if (hits.Count > 0)
            {
                var one = hits.FirstOrDefault(f => IshonchDesktop.Cheklar.KabinetAuto.HasDidoxPassword(f.Tin)) ?? hits[0];
                Log.Write($"CRM ishonchnoma: «{r.Firm}» -> {one.Name} ({one.Tin}) ro'yxatdan topildi");
                resolved = (one, (EImzoCert?)null, true);
            }
            else resolved = await ResolveFirmAsync(core, r.Firm, bases);
            if (resolved is not { } res0) { DovStatus(core, "Firma aniqlanmadi.", "err", true); return; }
            resolved = res0;
            var didox = new DidoxContracts();
            var token = await didox.TokenAsync(res0.firm, t => DovStatus(core, t), res0.cert);
            DovStatus(core, "Didox'da qoralama yaratilmoqda…");
            var res = await didox.CreateDovernostDraftAsync(token, res0.firm, new DovernostRequest(r.SupplierTin, r.SupplierName, r.ContractNo, r.ContractDate, r.Amount, r.Purpose), DateTime.Today);
            var text = $"Didox'da qoralama yaratildi: № {res.Number}, {res.Date} — {res.Expire} gacha" + (res.Agent.Length > 0 ? $", ishonchli shaxs: {res.Agent}" : "") + ". " + res.ContractNote;
            DovStatus(core, text.Trim(), res.ContractNote.Length > 0 ? "warn" : "ok", true, res.Number);
        }
        catch (Exception e)
        {
            Log.Error("CRM ishonchnoma", e);
            DovStatus(core, e.Message, "err", true);
        }
    }

    static void Status(CoreWebView2 core, string text, string level = "", bool done = false) =>
        Post(core, new { kind = "crmStatus", text, level, done });

    static async Task HandleAsync(CoreWebView2 core, Req req, IEnumerable<BaseEntry> bases)
    {
        CurrentKey.Value = req.Key;
        await HandleCoreAsync(core, req, bases);
    }

    static async Task HandleCoreAsync(CoreWebView2 core, Req req, IEnumerable<BaseEntry> bases)
    {
        Log.Write($"CRM shartnoma: firma «{req.Firm}», hamkor {req.Inn}");
        try
        {
            if (await ResolveFirmAsync(core, req.Firm, bases) is not { } resolved) return;
            var firms = new List<DidoxContracts.Firm> { resolved.firm };
            var pick = resolved.cert;
            var didox = new DidoxContracts();
            Exception? last = null;
            foreach (var firm in firms)
            {
                string? token = null;
                try
                {
                    Status(core, $"{firm.Name} ({firm.Tin}) Didox'i: shartnomalar qidirilmoqda…");
                    // Kesh: ro'yxat 1 kun saqlanadi (tugma qo'lda bosilsa — Didox'dan yangidan)
                    // «Didox ID» yozilgan: ro'yxat emas, aynan shu hujjat olinadi
                    if (!string.IsNullOrWhiteSpace(req.DocId))
                    {
                        token = await didox.TokenAsync(firm, t => Status(core, t), pick);
                        var one = await didox.ByIdAsync(token, req.DocId.Trim(), req.Inn);
                        if (one is null)
                        {
                            last = new InvalidOperationException($"{firm.Name} Didox'ida ID {req.DocId.Trim()} bo'yicha hujjat topilmadi — ID ni va firmani tekshiring.");
                            continue;
                        }
                        Log.Write($"CRM shartnoma: Didox ID {req.DocId.Trim()} bo'yicha");
                        await FillAsync(core, didox, firm, token, one, 1, req with { Force = true }, firms.Count > 1);
                        return;
                    }
                    var list = req.Force ? null : CrmCache.GetList(firm.Tin, req.Inn);
                    if (list is null)
                    {
                        token = await didox.TokenAsync(firm, t => Status(core, t), pick);
                        list = await didox.CandidatesAsync(token, req.Inn);
                        if (list.Count > 0) CrmCache.PutList(firm.Tin, req.Inn, list);
                    }
                    if (list.Count == 0) { last = new InvalidOperationException(NotFoundText(firm, req.Inn, bases)); continue; }
                    if (firms.Count > 1) Log.Write($"CRM shartnoma: «{req.Firm}» nomiga {firms.Count} ta STIR mos keldi ({string.Join(", ", firms.Select(f => f.Tin))}) — hozir {firm.Tin}");
                    if (list.Count == 1) { await FillAsync(core, didox, firm, token, list[0], 1, req, firms.Count > 1); return; }
                    // Bir nechta shartnoma: sahifada ro'yxat chiqadi, foydalanuvchi birini tanlaydi
                    Choices.Clear();
                    foreach (var x in list) Choices[x["doc_id"]?.ToString() ?? ""] = new Pending(firm, token, x, list.Count, req.Force, firms.Count > 1);
                    Post(core, new
                    {
                        kind = "crmList",
                        items = list.Select(x =>
                        {
                            var d = DidoxContracts.Describe(x);
                            return new { docId = x["doc_id"]?.ToString() ?? "", d.number, d.date, d.status, d.type };
                        }).ToList(),
                    });
                    return;
                }
                catch (DidoxLoginCancelledException e)
                {
                    // Foydalanuvchi o'zi to'xtatdi: keyingi STIR uchun yana kalit/parol so'ralmaydi
                    Log.Write($"CRM shartnoma: {firm.Tin} ga kirish bekor qilindi — {e.Message}");
                    // eslab qolingan firma bilan kirilmadi — keyingi bosishda kalitlar ro'yxati qayta chiqadi
                    if (resolved.remembered) DidoxContracts.RememberTin(req.Firm, null);
                    Status(core, e.Message + " «Didox'dan to'ldirish» ni qayta bosing.", "err", true);
                    return;
                }
                catch (Exception e)
                {
                    last = e; Log.Error("CRM shartnoma " + firm.Tin, e);
                    // tanlangan kalit bilan Didox'ga kirib bo'lmadi — tanlov eslab qolinmaydi
                    if (!resolved.remembered && pick is not null && token is null) DidoxContracts.RememberTin(req.Firm, null);
                }
            }
            Status(core, last?.Message ?? "Shartnoma topilmadi.", "err", true);
        }
        catch (Exception e)
        {
            Log.Error("CRM shartnoma", e);
            Status(core, "Xato: " + e.Message, "err", true);
        }
    }


    /// <summary>Shartnoma topilmaganda tushunarli izoh: STIR firmaning o'ziniki bo'lsa yoki shartnoma boshqa firmalarda bo'lsa.</summary>
    static string NotFoundText(DidoxContracts.Firm firm, string partnerInn, IEnumerable<BaseEntry> bases)
    {
        if (firm.Tin == partnerInn)
            return $"Hamkor STIRi ({partnerInn}) firmaning o'z STIRi bilan bir xil — CRM'dagi hamkor STIRini tekshiring.";
        var text = $"{firm.Name} Didox'ida {partnerInn} bilan shartnoma topilmadi.";
        // Ishonch keshidan (shu hamkor bo'yicha boshqa firmalarda avval topilgan shartnomalar)
        string Name(string tin) => bases.FirstOrDefault(b => b.Inn.Trim() == tin)?.Firm ?? tin;
        var other = CrmCache.ContractsWith(partnerInn).Where(x => x.FirmTin != firm.Tin).Take(4).ToList();
        if (other.Count > 0)
            text += " Bu hamkorning shartnomasi boshqa firmalarda bor: " + string.Join(", ", other.Select(o => $"{Name(o.FirmTin)} (№{o.Number}, {o.Date})")) + ".";
        return text;
    }
    static async Task FillAsync(CoreWebView2 core, DidoxContracts didox, DidoxContracts.Firm firm, string? token, JsonObject item, int total, Req req,
        bool ambiguousFirm = false)
    {
        var docId = item["doc_id"]?.ToString() ?? "";
        DidoxContract c;
        byte[]? pdf;
        string pdfNote;
        // Kesh: shu shartnoma avval to'liq o'qilgan bo'lsa (Didox + OCR + Gemini) — qayta so'rov yuborilmaydi
        if (!req.Force && CachedSigned(docId) is { } cached)
        {
            (c, pdfNote, pdf) = cached;
            pdfNote = string.Join("; ", new[] { pdfNote, "saqlangan ma'lumotdan (qayta so'rov yuborilmadi; yangilash uchun tugmani bosing)" }.Where(s => s.Length > 0));
        }
        else (c, pdfNote, pdf) = await ProcessAsync(core, didox, firm, token, item, req);
        var note = string.Join("; ", new[] { total > 1 ? $"jami {total} ta shartnomadan tanlangan" : "", c.Note, pdfNote }.Where(s => s.Length > 0));
        if (c.FirmAccount.Length > 0 && c.FirmAccount != req.Account)
            note = (note.Length > 0 ? note + "; " : "") + $"diqqat: shartnomadagi firma hisob raqami {c.FirmAccount} — tekshiring";
        if (ambiguousFirm)
            note = (note.Length > 0 ? note + "; " : "") + $"firma nomiga bir nechta STIR mos keldi, {firm.Tin} ({firm.Name}) Didox'idan olindi — tekshiring";
        Log.Write($"CRM shartnoma: {firm.Tin} / {req.Inn} -> {c.Number} {c.Date} ({c.Status})");
        Post(core, new
        {
            kind = "crmData",
            contract = new
            {
                c.DocId, c.Number, c.Date, c.ExpireDate, c.Status, c.PartnerName, c.PartnerAccount, c.PartnerMfo,
                sum = c.Sum, c.Purpose,
            },
            pdf = pdf is null ? null : Convert.ToBase64String(pdf),
            pdfName = "Shartnoma " + string.Concat(c.Number.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)) + ".pdf",
            note,
            sides = pdf is not null,
        });
        if (pdf is not null) await PostSidesAsync(core, c, pdf, firm);
    }

    /// <summary>
    /// Shartnoma rekvizitlari topilmaganda o'ng panel uchun tomonlar — faqat Didox hujjatining o'zidagi ma'lumot
    /// (CRM yoki fakturadagi hisob raqam aralashtirilmaydi: ular shartnomadagidan farq qilishi mumkin).
    /// </summary>
    public static object? Parties(DidoxContract c, string firmTin)
    {
        if (c.Sender is null || c.Receiver is null) return null;
        DidoxParty Mark(DidoxParty x) => x with { Ours = x.Tin.Length > 0 && x.Tin != c.PartnerTin };
        return new { sender = Mark(c.Sender), receiver = Mark(c.Receiver), known = true };
    }

    /// <summary>
    /// Shartnoma oxiridagi rekvizitlar (hujjatda qanday yozilgan bo'lsa shunday). Matnli sahifalar PDF ning o'z matnidan
    /// (OCR siz) olinadi; faqat rasm (skan) sahifalar OCR qilinadi.
    /// </summary>
    static async Task<List<RequisiteSide>?> RequisitesAsync(string docId, byte[] pdf, bool signed)
    {
        try
        {
            var pages = PdfOcr.TextLayer(pdf);
            if (pages is null || pages.Any(p => !PdfOcr.HasText(p)))
            {
                var ocr = await LayoutAsync(docId, pdf, signed);
                pages = pages is null ? ocr : pages.Select((p, i) => PdfOcr.HasText(p) || i >= ocr.Count ? p : ocr[i]).ToList();
            }
            var r = ContractRequisites.Find(pages);
            Log.Write($"CRM rekvizitlar {docId}: " + (r is null ? "topilmadi" : string.Join(" / ", r.Select(x => $"{x.Title} ({x.Lines.Count})"))));
            return r;
        }
        catch (Exception e) { Log.Error("CRM rekvizitlar", e); return null; }
    }

    /// <summary>O'ng panel: PDF ochilgandan keyin alohida yuboriladi (skan bo'lsa OCR biroz vaqt oladi, PDF kutib turmasin).</summary>
    static async Task PostSidesAsync(CoreWebView2 core, DidoxContract c, byte[] pdf, DidoxContracts.Firm? firm)
    {
        var req = await RequisitesAsync(c.DocId, pdf, IsSigned(c));
        Post(core, new { kind = "crmSides", docId = c.DocId, requisites = req, parties = Parties(c, firm?.Tin ?? "") });
    }

/// <summary>
    /// Shartnomani to'liq o'qiydi: Didox ma'lumoti, PDF, kerak bo'lsa OCR + shablon, Gemini maqsadi — va keshga yozadi.
    /// </summary>
    static async Task<(DidoxContract c, string pdfNote, byte[]? pdf)> ProcessAsync(CoreWebView2 core, DidoxContracts didox, DidoxContracts.Firm firm, string? token, JsonObject item, Req req)
    {
        DidoxContract c;
        byte[]? pdf;
        string pdfNote;
        // Token har safar shu firmaning sessiyasidan olinadi (ro'yxat ochilgandan beri eskirgan bo'lishi mumkin; saqlangani qayta so'rovsiz qaytadi)
        token = await didox.TokenAsync(firm, t => Status(core, t));
        c = await didox.DetailsAsync(token, item, req.Inn);
        Status(core, $"№{c.Number} topildi, PDF yuklanmoqda…");
        // Imzolanmagan shartnoma hali o'zgarishi mumkin — PDF har safar yangidan olinadi
        pdf = (req.Force || !IsSigned(c) ? null : CrmCache.GetPdf(c.DocId)) ?? await didox.PdfAsync(token, c.DocId);
        pdfNote = "";
        string? ocrText = null;
        var needPdf = c.SumIsDefault || c.ExpireDate.Length == 0 || c.PartnerAccount.Length == 0 || c.PartnerMfo.Length == 0
            || (GeminiPurpose.Available && c.ContractText.Trim().Length == 0);
        if (pdf is not null && needPdf)
            (c, pdfNote, ocrText) = await FromPdfAsync(core, c, pdf, req.Account);
        // Maqsad: Gemini shartnoma matni va fakturadagi tovarlardan, shartnoma tilida (bo'lmasa — oddiy qoidalar natijasi)
        if (GeminiPurpose.Available)
        {
            var text = c.ContractText.Trim().Length > 0 ? c.ContractText : ocrText ?? "";
            if (text.Length > 0 || c.InvoiceGoods.Length > 0)
            {
                Status(core, "Shartnoma maqsadi aniqlanmoqda (Gemini)…");
                if (await GeminiPurpose.DetectAsync(text, c.InvoiceGoods) is { } p)
                {
                    c = c with
                    {
                        Purpose = p.Purpose, PurposeSource = p.Source, PurposeOrigin = p.From,
                        Note = string.Join("; ", c.Note.Split("; ").Where(n => n.Length > 0 && !n.Contains("maqsad"))),
                    };
                    var whereFrom = p.From == "faktura" || p.Source.Length == 0
                        ? "fakturadagi tovarlardan"
                        : "shartnomadan: «" + (p.Source.Length > 90 ? p.Source[..90] + "…" : p.Source) + "» (👁 da sariq)";
                    pdfNote = string.Join("; ", new[] { pdfNote, "maqsad Gemini orqali " + whereFrom + " — tekshiring" }.Where(s => s.Length > 0));
                }
            }
        }
        CrmCache.PutDoc(c, pdfNote, pdf);
        return (c, pdfNote, pdf);
    }

    /// <summary>
    /// Didox ma'lumotida yo'q maydonlarni (summa, amal qilish muddati, hamkor hisob raqami, MFO) shartnoma PDF idan
    /// OCR + shablon bilan to'ldiradi. Didox'dagi tayyor qiymatlar o'zgartirilmaydi.
    /// </summary>
    static async Task<(DidoxContract c, string note, string? text)> FromPdfAsync(CoreWebView2 core, DidoxContract c, byte[] pdf, string firmAccount)
    {
        try
        {
            Status(core, "Shartnoma PDF i o'qilmoqda (OCR)…");
            var text = PdfOcr.TextOf(await LayoutAsync(c.DocId, pdf, IsSigned(c)));
            var f = ContractPdfTemplate.Parse(text, firmAccount, c.FirmMfo);
            var got = new List<string>();
            if (c.SumIsDefault && f.Sum is > 0)
            {
                c = c with { Sum = f.Sum.Value, SumIsDefault = false, Note = string.Join("; ", c.Note.Split("; ").Where(n => n != ContractTerms.NoSumNote)) };
                got.Add("summa");
            }
            if (c.ExpireDate.Length == 0 && f.ExpireDate is { } exp) { c = c with { ExpireDate = exp }; got.Add("muddat"); }
            if (c.PartnerAccount.Length == 0 && f.PartnerAccount is { } acc) { c = c with { PartnerAccount = acc }; got.Add("hisob raqam"); }
            if (c.PartnerMfo.Length == 0 && f.PartnerMfo is { } mfo) { c = c with { PartnerMfo = mfo }; got.Add("MFO"); }
            Log.Write($"CRM shartnoma PDF OCR: {text.Length} belgi, topildi: {string.Join(", ", got)}");
            var note = got.Count > 0 ? "PDF dan (OCR) olindi: " + string.Join(", ", got) + " — tekshiring" : "";
            // Kirill OCR tili yo'q kompyuterda rus/o'zbek (kirill) shartnoma matni o'qilmaydi — sababi aytiladi
            if (!PdfOcr.HasCyrillic)
            {
                Log.Write("PDF OCR: Windows'da rus tili OCR to'plami o'rnatilmagan — kirill matn o'qilmaydi");
                note = string.Join("; ", new[] { note, "Windows'da rus tili OCR to'plami yo'q — kirill shartnoma matni o'qilmadi (Sozlamalar → Vaqt va til → Til → Rus tili → «Matnni optik aniqlash» ni o'rnating)" }.Where(x => x.Length > 0));
            }
            else if (PdfOcr.Quality(text) < 40)
                note = string.Join("; ", new[] { note, "PDF matni deyarli o'qilmadi (skaner sifati past bo'lishi mumkin) — maydonlarni qo'lda tekshiring" }.Where(x => x.Length > 0));
            return (c, note, text);
        }
        catch (Exception e)
        {
            Log.Error("CRM shartnoma PDF OCR", e);
            return (c, "PDF o'qilmadi (OCR): " + e.Message, null);
        }
    }

    static async Task PickAsync(CoreWebView2 core, Req req)
    {
        CurrentKey.Value = req.Key;
        await PickCoreAsync(core, req);
    }

    static async Task PickCoreAsync(CoreWebView2 core, Req req)
    {
        try
        {
            if (req.DocId is null || !Choices.TryGetValue(req.DocId, out var p))
            {
                Status(core, "Ro'yxat eskirgan: «Didox'dan to'ldirish» ni qayta bosing.", "err", true);
                return;
            }
            Status(core, "Tanlangan shartnoma Didox'dan o'qilmoqda…");
            await FillAsync(core, new DidoxContracts(), p.Firm, p.Token, p.Item, p.Total, req with { Force = req.Force || p.Force }, p.AmbiguousFirm);
        }
        catch (Exception e)
        {
            Log.Error("CRM shartnoma (tanlash)", e);
            Status(core, "Xato: " + e.Message, "err", true);
        }
    }

    static bool IsSigned(DidoxContract c) => c.Status.StartsWith("Imzolangan", StringComparison.Ordinal);

    /// <summary>Kesh faqat imzolangan shartnoma uchun ishlatiladi: imzolanmagani (holati, matni, PDF i) hali o'zgarishi mumkin.</summary>
    static (DidoxContract c, string note, byte[]? pdf)? CachedSigned(string docId) =>
        CrmCache.GetDoc(docId) is { } hit && IsSigned(hit.c) ? hit : null;

    /// <summary>Sahifa rasmlari va OCR natijasi: avval keshdan, bo'lmasa PDF OCR qilinib keshga yoziladi.</summary>
    static async Task<List<OcrPage>> LayoutAsync(string docId, byte[] pdf, bool signed)
    {
        // Imzolanmagan shartnomaning PDF i o'zgarishi mumkin — OCR keshi faqat imzolangani uchun
        if (signed && CrmCache.GetLayout(docId) is { } cached) return cached;
        var pages = await PdfOcr.ReadLayoutAsync(pdf);
        CrmCache.PutLayout(docId, pages);
        return pages;
    }

    /// <summary>Ko'rish oynasida belgilanadigan maydonlar: maqsad manbasi — sariq, qolganlari boshqa ranglarda.</summary>
    static List<HighlightTarget> Targets(DidoxContract c)
    {
        var t = new List<HighlightTarget>
        {
            new("maqsad", "Maqsad", c.Purpose, "#fde047", Quote: c.PurposeOrigin == "faktura" ? null : c.PurposeSource),
        };
        if (!c.SumIsDefault && c.Sum > 0)
            t.Add(new("summa", "Summa", c.Sum.ToString("#,0.##", System.Globalization.CultureInfo.InvariantCulture).Replace(',', ' '), "#f9a8d4",
                Digits: decimal.Truncate(c.Sum).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (c.Date.Length >= 10) t.Add(new("sana", "Sana", c.Date[..10], "#c4b5fd", Date: c.Date[..10]));
        if (c.ExpireDate.Length >= 10) t.Add(new("muddat", "Amal qilish muddati", c.ExpireDate[..10], "#93c5fd", Date: c.ExpireDate[..10]));
        if (c.PartnerAccount.Length > 0) t.Add(new("hisob", "Hamkor hisob raqami", c.PartnerAccount, "#86efac", Digits: c.PartnerAccount));
        if (c.PartnerMfo.Length > 0) t.Add(new("mfo", "MFO", c.PartnerMfo, "#fdba74", Digits: c.PartnerMfo));
        return t;
    }

    /// <summary>
    /// Ro'yxatdagi shartnomani tanlashdan oldin ko'rish: shartnoma to'liq o'qiladi (Didox + OCR + Gemini, keshga yoziladi),
    /// keyin alohida oynada sahifalar ko'rsatiladi — maqsad olingan joy sariq, summa/sana/hisob/MFO boshqa ranglarda belgilangan.
    /// U yerdagi «Shu shartnomani tanlash» CRM oynasini to'ldiradi (keshdan — qayta so'rovsiz).
    /// </summary>
    static async Task PreviewAsync(CoreWebView2 core, Req req, WebTab tab)
    {
        CurrentKey.Value = req.Key;
        try
        {
            var docId = req.DocId ?? "";
            Choices.TryGetValue(docId, out var p);
            DidoxContract c;
            string pdfNote;
            byte[]? pdf;
            if (CachedSigned(docId) is { } cached) (c, pdfNote, pdf) = cached;
            else if (p is not null) (c, pdfNote, pdf) = await ProcessAsync(core, new DidoxContracts(), p.Firm, p.Token, p.Item, req with { Force = false });
            // Ro'yxatsiz to'ldirilgan (bitta shartnoma yoki Didox ID bo'yicha) — hozirgina o'qilgani keshda turibdi
            else if (docId.Length > 0 && CrmCache.GetDoc(docId) is { } any) (c, pdfNote, pdf) = any;
            else
            {
                Post(core, new { kind = "crmPdf", docId = req.DocId, error = "Ro'yxat eskirgan: «Didox'dan to'ldirish» ni qayta bosing." });
                return;
            }
            if (pdf is null)
            {
                Post(core, new { kind = "crmPdf", docId, error = "Didox shartnoma PDF ini bermadi." });
                return;
            }
            var d = p is null ? (number: c.Number, date: c.Date, status: c.Status, type: "") : DidoxContracts.Describe(p.Item);
            if (!req.Marks)
            {
                // Sahifaning o'zida: chapda PDF asl ko'rinishida, o'ngda yuboruvchi va qabul qiluvchi
                Post(core, new
                {
                    kind = "crmPdf", docId, d.number, d.date, d.status,
                    pdf = Convert.ToBase64String(pdf),
                    sides = true,
                });
                await PostSidesAsync(core, c, pdf, p?.Firm);
                return;
            }
            Status(core, "Shartnoma sahifalari tayyorlanmoqda (OCR)…");
            var pages = await LayoutAsync(docId, pdf, IsSigned(c));
            var found = Targets(c).Select(t => (t, ContractHighlights.Find(pages, t))).ToList();
            var title = string.Join(" · ", new[] { $"Shartnoma №{d.number}", d.date, d.status, d.type }.Where(x => x.Length > 0));
            var purposeNote = c.PurposeOrigin == "faktura" || c.PurposeSource.Length == 0
                ? "Maqsad shartnoma matnidan emas, oxirgi fakturadagi tovarlardan olingan — PDF da sariq belgi yo'q."
                : found[0].Item2.Count > 0
                    ? "Sariq — maqsad olingan joy: «" + c.PurposeSource + "»"
                    : "Maqsad manbasi PDF da aniq topilmadi (OCR farqi bo'lishi mumkin): «" + c.PurposeSource + "»";
            var html = ContractHighlights.Html(title, pages, found, purposeNote, "../../shartnoma/" + Path.GetFileName(CrmCache.PdfPath(docId)));
            var path = CrmCache.PutViewHtml(docId, html);
            var key = req.Key;
            await PdfViewerForm.ShowAsync(tab.FindForm(), path, title, () => Post(core, new { kind = "crmChoose", docId, key }));
            Post(core, new { kind = "crmPdf", docId, opened = true, number = d.number });
        }
        catch (Exception e)
        {
            Log.Error("CRM shartnoma (ko'rish)", e);
            Post(core, new { kind = "crmPdf", docId = req.DocId, error = "Xato: " + e.Message });
        }
    }
}
