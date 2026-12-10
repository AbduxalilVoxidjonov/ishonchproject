using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using IshonchCore.Ai;
using IshonchCore.Audit;
using IshonchCore.Checks;
using IshonchCore.Reports;
using IshonchDesktop.Models;

namespace IshonchDesktop.Shell;

// Yangi interfeys (shell-ui, WebView2 ichida) bilan aloqa protokoli. WinForms va WebView2 ga bog'liq emas —
// tests/ShellTests da istalgan OS da tekshiriladi. TypeScript tomoni: shell-ui/src/lib/types.ts.
//
// Sahifa → C#:  {"id": 7, "method": "base.open", "args": {"id": 12, "action": "marking"}}
// C# → sahifa:  {"id": 7, "ok": true, "result": null}   yoki   {"id": 7, "ok": false, "error": "…"}
// C# hodisasi:  {"event": "state.changed", "data": {…}}

public sealed record BaseDto(int Id, int? No, string Firm, string Inn, string Accountant, string Db, string Server,
    string Sector, string Url, int? PinOrder);

/// <param name="Platform">"windows" yoki "mac" — macOS da Windows ga xos bo'limlar (1C oynasi, markirovka panellari) ko'rsatilmaydi.</param>
public sealed record AppDto(string Name, string Version, string SupportPhone, string SupportTelegram, string DataFolder, string Platform = "windows", bool Full = true);

/// <param name="HasToken">Yangilash paroli (yopiq repozitoriy tokeni) saqlangan. Parolning o'zi sahifaga yuborilmaydi.</param>
public sealed record UpdateDto(bool Checking, string? Banner, bool HasToken = false);

public sealed record ShellStateDto(AppDto App, IReadOnlyList<BaseDto> Bases, int? SelectedId, UpdateDto Update);

/// <summary>Bazaning 1C (OData) ulanishi: parolning o'zi hech qachon sahifaga yuborilmaydi.</summary>
public sealed record OneCInfoDto(string ODataUrl, string User, bool HasPassword, bool Remembered, bool CanRemember,
    string Mode, string ComServer, string ComBase, string ComStatus);

public sealed record OneCTestDto(bool Ok, string Message, int Objects);

/// <summary>ERI kalit (E-IMZO): parolning o'zi sahifaga yuborilmaydi, faqat saqlangan-saqlanmagani.</summary>
public sealed record KeyPasswordDto(string Serial, string Title, string File, bool Expired, bool HasPassword, bool Active = true);

/// <param name="Error">E-IMZO ishlamayotgan bo'lsa — sababi; ro'yxat bo'sh bo'ladi.</param>
public sealed record KeyPasswordsDto(IReadOnlyList<KeyPasswordDto> Keys, string Error);

/// <summary>Integratsiyalar holati: kalit va tokenlarning o'zi hech qachon sahifaga yuborilmaydi.</summary>
public sealed record IntegrationsDto(bool AiConfigured, string KnowledgePath, int KnowledgeFiles, bool TelegramConfigured, string TelegramChatId,
    bool AllowWrite, string DigestTime, bool DigestWeekdaysOnly);

/// <summary>«Hamma firmalar» tekshiruvi: nechta baza bor, nechtasida 1C login saqlangan, oxirgi natija.</summary>
public sealed record BatchInfoDto(int Total, int Ready, bool Running, string? LastDate, IReadOnlyList<BatchCheckRow> LastRows);

/// <summary>MCP (AI ilovalari ulanishi) holati.</summary>
public sealed record McpInfoDto(bool Running, bool ClaudeInstalled, bool ClaudeConnected, string ManualConfig, int ReadyBases);

public sealed record UpcomingDto(string Id, string Title, string Due, int DaysLeft, string Note);

public sealed record RemindersDto(IReadOnlyList<IshonchCore.Planner.Reminder> All, IReadOnlyList<UpcomingDto> Upcoming);

/// <summary>Saqlangan fayl (Hujjatlar\Ishonch\…): papka avtomatik ochiladi.</summary>
public sealed record SavedFileDto(string Path, string Name, bool SentToTelegram);

/// <summary>Ko'p bazali yig'ish uchun baza (1C login va paroli saqlangan).</summary>
public sealed record ReadyBaseDto(int Id, string Firm, string Db, bool Ready = true);

/// <summary>Ko'p baza ОСВ: bitta baza holati (jarayon hodisasi va yakuniy jadval qatori).</summary>
public sealed record MultiOsvRowDto(int Id, string Firm, string Db, string Status, int Rows, decimal? CloseDr, decimal? CloseCr, string? Error, double Seconds);

public sealed record MultiOsvDto(IReadOnlyList<MultiOsvRowDto> Rows, SavedFileDto? File);

/// <summary>Kirim to'ldirish sozlamalari (sahifadan).</summary>
public sealed record PurchaseOptionsDto(string Marked, string Unmarked, string Furniture, string Division, string Words, int Months);

public sealed record TelegramTestDto(bool Ok, string Message);

/// <summary>Sotib bo'lmaydigan markirovka kodi (Marking/UnsellableStore).</summary>
/// <summary>E-POS chekining bitta qatori (summalar so'mda).</summary>
public sealed record EposItemDto(string Name, string ClassCode, decimal Qty, decimal Sum, int VatPercent, decimal Vat, string Label);

/// <summary>E-POS orqali yaratilgan fiskal chek: sotuv yoki qaytarish (Epos/EposJournal).</summary>
public sealed record EposReceiptDto(string Id, string Kind, string Time, string Firm, string Inn, string Db, string Module, string TerminalId,
    string ReceiptSeq, string FiscalSign, string FiscalTime, string QrUrl, decimal Total, decimal Cash, decimal Card,
    IReadOnlyList<EposItemDto> Items, string? RefundOf, string? RefundedBy, bool Legacy, string Source = "ishonch", string ExternalId = "");

public sealed record UnsellableDto(string Code, string Firm, string Inn, string Db, string Warehouse, string Name, string Product, string Reason, string Time);

public sealed record UnsellableKeyDto(string Inn, string Db, string Code);

/// <summary>Interfeys so'raydigan ishlar. ShellHost ularni MainForm dagi mavjud Open… metodlariga va IshonchCore ga uzatadi.</summary>
public interface IShellActions
{
    ShellStateDto GetState();
    BaseEntry? FindBase(int id);
    void SelectBase(BaseEntry b);
    /// <summary>Tanlovni bekor qilish (bazalar ro'yxatida qatordan tashqariga bosilganda).</summary>
    void ClearSelection();
    void SetPinned(BaseEntry b, bool pinned);
    /// <summary>action — <see cref="ShellProtocol.BaseActions"/> dan biri (tekshirilgan).</summary>
    void OpenForBase(BaseEntry b, string action);
    /// <summary>target — <see cref="ShellProtocol.AppTargets"/> dan biri (tekshirilgan).</summary>
    void OpenApp(string target);
    void ReloadBases();
    void OpenBasesFile();
    void CheckUpdates();
    void InstallUpdate();
    /// <summary>Yangilash parolini saqlash (bo'sh — o'chirish) va yangilanishni tekshirish.</summary>
    void SetUpdateToken(string token) { }
    /// <summary>action — <see cref="ShellProtocol.HelpActions"/> dan biri (tekshirilgan).</summary>
    void Help(string action);
    void Copy(string text);

    OneCInfoDto GetOneC(BaseEntry b);
    /// <summary>password null — o'zgarmaydi (faqat login yoki «eslab qolish» o'zgaradi).</summary>
    /// <summary>Bir xil login va parolni tanlangan bazalarga qo'llash (rejim — COM); parol shifrlanib saqlanadi.</summary>
    int ApplyCommonLogin(IReadOnlyList<int> ids, string user, string password) => throw new ShellException("Mavjud emas.");
    void SaveOneC(BaseEntry b, string user, string? password, bool remember, string mode, string comServer, string comBase);
    /// <summary>comcntr.dll ni ro'yxatdan o'tkazish (Windows administrator ruxsati bilan).</summary>
    Task<OneCTestDto> RegisterComAsync(CancellationToken ct);
    Task<OneCTestDto> TestOneCAsync(BaseEntry b, CancellationToken ct);
    /// <summary>ERI kalitlar va ularning parollari saqlanganmi (E-IMZO dan o'qiladi).</summary>
    Task<KeyPasswordsDto> ListKeyPasswordsAsync(CancellationToken ct) => Task.FromResult(new KeyPasswordsDto([], "Faqat Windows da."));
    void SaveKeyPassword(string serial, string password) { }
    void RemoveKeyPassword(string serial) { }
    /// <summary>«Doim ishlatiladi» belgisi: olingan kalit dasturning boshqa joylarida ko'rinmaydi.</summary>
    void SetKeyActive(string serial, bool active) { }
    /// <summary>kind — <see cref="ShellProtocol.ReportKinds"/> dan biri; davr tekshirilgan; account — hisob tahlili uchun (tekshirilgan).</summary>
    Task<ReportTable> RunReportAsync(BaseEntry b, string kind, Period period, string? account, CancellationToken ct);
    /// <summary>Oxirgi ko'rsatilgan jadval (hisobot, akt, import natijasi) Excel ga.</summary>
    SavedFileDto ExportLastReport();

    IntegrationsDto GetIntegrations();
    /// <summary>apiKey null — o'zgarmaydi, "" — o'chiriladi.</summary>
    Task SaveAiAsync(string? apiKey, string? knowledgePath, CancellationToken ct);
    /// <summary>b null — bazasiz (faqat bilimlar bazasi). conversation — sahifa bergan suhbat ID si (tekshirilgan).</summary>
    Task<AssistantReply> AskAsync(BaseEntry? b, string conversation, string message, CancellationToken ct);
    void ResetChat(string conversation);
    /// <summary>token null — o'zgarmaydi, "" — o'chiriladi.</summary>
    void SaveTelegram(string? token, string chatId);
    Task<TelegramTestDto> TestTelegramAsync(CancellationToken ct);
    /// <summary>Matn va (bo'lsa) jadval CSV fayl sifatida.</summary>
    Task SendTelegramAsync(string title, string text, string? tsv, CancellationToken ct);
    /// <summary>Bank ko'chirmasi (1CClientBankExchange) → import oldidan ko'rib chiqish jadvali. 1C ga yozmaydi.</summary>
    Task<ReportTable> PreviewBankImportAsync(BaseEntry b, byte[] file, CancellationToken ct);
    /// <summary>Tanlangan to'lovlar uchun 1C da qoralama (o'tkazilmagan) hujjatlar — foydalanuvchi tasdiqlagandan keyin.</summary>
    Task<ReportTable> CreateBankDocumentsAsync(BaseEntry b, byte[] file, IReadOnlyList<int> lines, CancellationToken ct);
    /// <summary>my.soliq.uz cheklari fayli → kunma-kun yig'indi (1C ga tegmaydi).</summary>
    IReadOnlyList<UnsellableDto> ListUnsellable();
    /// <summary>E-POS orqali yaratilgan cheklar (sotuv va qaytarish), yangisi birinchi.</summary>
    IReadOnlyList<EposReceiptDto> ListEposReceipts();
    /// <summary>Sotuv chekini qaytarish (vozvrat): tasdiq so'raladi, HAQIQIY qaytarish cheki yaratiladi. Natija matni.</summary>
    Task<string> RefundEposAsync(string id, CancellationToken ct);
    /// <summary>E-POS Communicator bazasidagi cheklarni faqat o'qib jurnalga qo'shadi. Natija matni.</summary>
    Task<string> ImportEposAsync(CancellationToken ct);
    void RemoveUnsellable(IReadOnlyList<UnsellableKeyDto> keys);

    /// <summary>Bitta baza tekshiruvi (qoidalar bo'yicha, faqat o'qiydi).</summary>
    Task<CheckReport> RunChecksAsync(BaseEntry b, DateOnly date, CancellationToken ct);
    BatchInfoDto GetBatchInfo();
    /// <summary>1C login saqlangan barcha bazalar tekshiruvi; jarayon «checks.progress» hodisalari bilan.</summary>
    Task<IReadOnlyList<BatchCheckRow>> RunBatchChecksAsync(DateOnly date, CancellationToken ct);
    void CancelBatchChecks();
    /// <summary>Oxirgi «hamma firmalar» natijasi Excel ga.</summary>
    SavedFileDto ExportBatchChecks();
    /// <summary>Akt sverka uchun kontragentlar (qarzi bor yoki bo'lganlar).</summary>
    Task<IReadOnlyList<string>> ActPartiesAsync(BaseEntry b, DateOnly date, CancellationToken ct);
    Task<ReportTable> ActAsync(BaseEntry b, Period period, string party, CancellationToken ct);
    /// <summary>format — "docx" yoki "xlsx"; telegram — saqlangach Telegramga ham yuborish.</summary>
    Task<SavedFileDto> SaveActAsync(BaseEntry b, Period period, string party, string format, bool telegram, CancellationToken ct);
    IReadOnlyList<JournalEntry> Journal(int limit);
    /// <summary>Bank ko'chirmasi ↔ 1C bank hujjatlari (faqat o'qish).</summary>
    Task<ReportTable> CompareBankAsync(BaseEntry b, byte[] file, CancellationToken ct);
    /// <summary>Soliq hisob-fakturalari (ESF eksporti) ↔ 1C sotuv/xarid hujjatlari (faqat o'qish).</summary>
    Task<ReportTable> CompareEsfAsync(BaseEntry b, byte[] file, string fileName, Period period, CancellationToken ct);
    /// <summary>«1C ga yozishga ruxsat» — o'chiq bo'lsa 1C ga hech qanday yozuv bajarilmaydi.</summary>
    void SetAllowWrite(bool allow);
    /// <summary>Kunlik dayjest: time — «HH:mm» yoki "" (o'chirish).</summary>
    void SaveDigest(string time, bool weekdaysOnly);
    /// <summary>Dayjestni hozir yuborish (hamma firmalar tekshiruvi + Telegram).</summary>
    Task<TelegramTestDto> SendDigestNowAsync(CancellationToken ct);
    /// <summary>Barcha eslatmalar va 45 kun ichidagi muddatlar.</summary>
    RemindersDto GetReminders();
    /// <summary>Qo'shish yoki o'zgartirish (Id bo'sh — yangi). Tekshirilgan.</summary>
    RemindersDto SaveReminder(IshonchCore.Planner.Reminder r);
    RemindersDto RemoveReminder(string id);
    Task<IReadOnlyList<IshonchCore.Planner.CurrencyRate>> RatesAsync(CancellationToken ct);
    McpInfoDto GetMcpInfo();
    /// <summary>Qarz xatlari (Word): kind — "reminder" yoki "confirm"; minAmount ≥ 0.</summary>
    Task<SavedFileDto> SaveDebtLettersAsync(BaseEntry b, DateOnly date, string kind, decimal minAmount, CancellationToken ct);
    /// <summary>Claude Desktop sozlamasiga «ishonch» MCP serverini qo'shish.</summary>
    string ConnectClaudeDesktop();

    // ---- BuxgalteriyaOfisi dan olingan bo'limlar (ShellService.Automation.cs) ----
    /// <summary>1C login va paroli saqlangan bazalar (ko'p bazali yig'ish uchun).</summary>
    IReadOnlyList<ReadyBaseDto> MultiOsvBases() => [];
    /// <summary>Tanlangan bazalardan «ОСВ по счету» → bitta Excel; jarayon «multiOsv.progress» hodisalari bilan.</summary>
    Task<MultiOsvDto> RunMultiOsvAsync(IReadOnlyList<int> ids, Period period, string account, string kind, CancellationToken ct) => throw new ShellException("Mavjud emas.");
    void CancelMultiOsv() { }
    /// <summary>ids null — tekshirish (1C ga yozilmaydi); aks holda faqat shu hujjatlar to'ldirilib o'tkaziladi.</summary>
    Task<ReportTable> BankPostAsync(BaseEntry b, Period period, IReadOnlyList<string>? ids, CancellationToken ct) => throw new ShellException("Mavjud emas.");
    void OpenBankRules() { }
    Task<IReadOnlyList<string>> PurchaseWarehousesAsync(BaseEntry b, CancellationToken ct) => throw new ShellException("Mavjud emas.");
    Task<ReportTable> PurchaseFillAsync(BaseEntry b, Period period, PurchaseOptionsDto options, IReadOnlyList<string>? ids, CancellationToken ct) => throw new ShellException("Mavjud emas.");
    void CancelDocJob() { }
}

public static class ShellProtocol
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Tanlangan baza bilan ochiladigan bo'limlar.</summary>
    public static readonly IReadOnlySet<string> BaseActions = new HashSet<string>(StringComparer.Ordinal)
        { "oneC", "soliq", "marking", "unmarked", "doverennost", "debtor", "material", "u4790", "markCheck" };

    /// <summary>Bazaga bog'liq bo'lmagan bo'limlar ("soliq" va "markCheck" — umumiy, firmasiz).</summary>
    public static readonly IReadOnlySet<string> AppTargets = new HashSet<string>(StringComparer.Ordinal)
        { "soliq", "markCheck", "batchDebtor", "elektr", "crm", "didox", "cheklar", "soliqCabinet", "ijara", "unmarkedCom", "markedCom" };

    public static readonly IReadOnlySet<string> HelpActions = new HashSet<string>(StringComparer.Ordinal)
        { "copyPhone", "telegram", "problemLog", "dataFolder", "updateSettings", "about" };

    /// <summary>Hisobot turlari (IshonchCore.Reports.AccountingReports).</summary>
    /// <summary>1C ulanish rejimlari.</summary>
    public static readonly IReadOnlySet<string> OneCModes = new HashSet<string>(StringComparer.Ordinal) { "auto", "com", "odata", "web" };

    public static readonly IReadOnlySet<string> ReportKinds = new HashSet<string>(StringComparer.Ordinal)
        { "trialBalance", "accountAnalysis", "cash", "bank", "debts", "aging", "sales", "stock", "fixedAssets" };

    /// <summary>Buferga nusxalanadigan matnning eng katta uzunligi (hisobot jadvali ham sig'sin).</summary>
    public const int MaxCopyLength = 2_000_000;

    public const int MaxLoginLength = 200;
    public const int MaxQuestionLength = 8_000;
    public const int MaxPathLength = 400;
    public const int MaxPartyLength = 300;

    public static readonly IReadOnlySet<string> DocFormats = new HashSet<string>(StringComparer.Ordinal) { "docx", "xlsx" };

    static readonly Regex ConversationId = new("^[a-z0-9-]{1,40}$", RegexOptions.CultureInvariant);

    public static BaseDto ToDto(BaseEntry b, IReadOnlyList<string> pinnedKeys)
    {
        var pin = IndexOf(pinnedKeys, b.ProfileKey);
        return new BaseDto(b.Id, b.No, b.Firm, b.Inn, b.Accountant, b.Db, b.Server, b.Sector, b.Url, pin < 0 ? null : pin);
    }

    static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++) if (list[i] == value) return i;
        return -1;
    }

    /// <summary>C# dan sahifaga hodisa.</summary>
    public static string Event(string name, object? data) =>
        JsonSerializer.Serialize(new { @event = name, data }, Json);

    /// <summary>
    /// Sahifadan kelgan bitta xabarni bajaradi va javob JSON ini qaytaradi. So'rov bo'lmasa (id yoki method yo'q) — null.
    /// Amal ichidagi xato javobga matn sifatida qaytadi, dasturni yiqitmaydi.
    /// </summary>
    public static async Task<string?> HandleAsync(string messageJson, IShellActions actions, Action<Exception>? onError = null,
        CancellationToken ct = default)
    {
        int id;
        string method;
        JsonElement args;
        try
        {
            using var doc = JsonDocument.Parse(messageJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number || !idEl.TryGetInt32(out id)
                || !root.TryGetProperty("method", out var mEl) || mEl.ValueKind != JsonValueKind.String)
                return null;
            method = mEl.GetString()!;
            args = root.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Object ? a.Clone() : default;
        }
        catch (JsonException)
        {
            return null;
        }

        try
        {
            var result = await DispatchAsync(method, args, actions, ct);
            return JsonSerializer.Serialize(new { id, ok = true, result }, Json);
        }
        catch (Exception e) when (e is ShellException or ReportException or IshonchCore.OneC.OneCException or IshonchCore.Telegram.TelegramException or IshonchCore.OneC.Com.ComNotAvailableException)
        {
            // Kutilgan xato (noto'g'ri so'rov, 1C javobi): foydalanuvchiga matn sifatida
            return JsonSerializer.Serialize(new { id, ok = false, error = e.Message }, Json);
        }
        catch (Exception e)
        {
            onError?.Invoke(e);
            return JsonSerializer.Serialize(new { id, ok = false, error = "Bajarib bo'lmadi: " + e.Message }, Json);
        }
    }

    static async Task<object?> DispatchAsync(string method, JsonElement args, IShellActions a, CancellationToken ct)
    {
        switch (method)
        {
            case "state.get":
                return a.GetState();
            case "base.select":
                a.SelectBase(Base(args, a));
                return null;
            case "base.unselect":
                a.ClearSelection();
                return null;
            case "base.pin":
                a.SetPinned(Base(args, a), Bool(args, "pinned"));
                return null;
            case "base.open":
                a.OpenForBase(Base(args, a), OneOf(args, "action", BaseActions));
                return null;
            case "app.open":
                a.OpenApp(OneOf(args, "target", AppTargets));
                return null;
            case "bases.reload":
                a.ReloadBases();
                return null;
            case "bases.openFile":
                a.OpenBasesFile();
                return null;
            case "update.check":
                a.CheckUpdates();
                return null;
            case "update.install":
                a.InstallUpdate();
                return null;
            case "update.setToken":
                a.SetUpdateToken(Str(args, "token").Trim());
                return null;
            case "help.run":
                a.Help(OneOf(args, "action", HelpActions));
                return null;
            case "clipboard.copy":
                var text = Str(args, "text");
                if (text.Length == 0) throw new ShellException("Nusxalash uchun matn bo'sh.");
                if (text.Length > MaxCopyLength) throw new ShellException("Matn juda uzun.");
                a.Copy(text);
                return null;

            case "onec.get":
                return a.GetOneC(Base(args, a));
            case "onec.save":
            {
                var b = Base(args, a);
                var user = Str(args, "user").Trim();
                // «1C oynasi orqali» rejimida login kerak emas — buxgalter 1C ga o'zi kiradi
                if (user.Length == 0 && Opt(args, "mode") != "web") throw new ShellException("1C foydalanuvchi nomini kiriting.");
                if (user.Length > MaxLoginLength) throw new ShellException("Foydalanuvchi nomi juda uzun.");
                var password = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("password", out var p) && p.ValueKind == JsonValueKind.String
                    ? p.GetString()
                    : null;
                if (password is { Length: > MaxLoginLength }) throw new ShellException("Parol juda uzun.");
                var mode = Opt(args, "mode") ?? "auto";
                if (!OneCModes.Contains(mode)) throw new ShellException("Ulanish rejimi noto'g'ri.");
                var comServer = Str(args, "comServer").Trim();
                var comBase = Str(args, "comBase").Trim();
                if (comServer.Length > MaxLoginLength || comBase.Length > MaxLoginLength || (comServer + comBase).Any(char.IsControl))
                    throw new ShellException("COM server yoki baza nomi noto'g'ri.");
                a.SaveOneC(b, user, password, Bool(args, "remember"), mode, comServer, comBase);
                return null;
            }
            case "onec.applyCommon":
            {
                var user = Str(args, "user").Trim();
                var password = Str(args, "password");
                if (user.Length is 0 or > MaxLoginLength || password.Length is 0 or > MaxLoginLength) throw new ShellException("Login va parolni kiriting.");
                var ids = Ints(args, "ids");
                if (ids.Count is 0 or > 1000) throw new ShellException("Bazalar tanlanmagan.");
                return new { count = a.ApplyCommonLogin(ids, user, password) };
            }
            case "onec.test":
                return await a.TestOneCAsync(Base(args, a), ct);
            case "keys.list":
                return await a.ListKeyPasswordsAsync(ct);
            case "keys.save":
            {
                var pw = Str(args, "password");
                if (pw.Length is 0 or > 200) throw new ShellException("Kalit parolini kiriting.");
                a.SaveKeyPassword(Str(args, "serial").Trim(), pw);
                return null;
            }
            case "keys.active":
                a.SetKeyActive(Str(args, "serial").Trim(), Bool(args, "active"));
                return null;
            case "keys.remove":
                a.RemoveKeyPassword(Str(args, "serial").Trim());
                return null;
            case "onec.registerCom":
                return await a.RegisterComAsync(ct);
            case "report.run":
            {
                var b = Base(args, a);
                var kind = OneOf(args, "kind", ReportKinds);
                var period = new Period(Date(args, "from"), Date(args, "to"));
                period.Validate();
                string? account = null;
                if (kind == "accountAnalysis")
                {
                    account = Str(args, "account").Trim();
                    if (!AccountingReports.IsAccountCode(account)) throw new ShellException("Hisob kodi noto'g'ri (masalan 5010 yoki 60.01).");
                }
                return await a.RunReportAsync(b, kind, period, account, ct);
            }
            case "report.excel":
            {
                return a.ExportLastReport();
            }
            case "settings.get":
                return a.GetIntegrations();
            case "ai.save":
            {
                var key = Opt(args, "apiKey");
                if (key is { Length: > 0 } && (key.Length > 300 || key.Any(char.IsWhiteSpace) || !key.StartsWith("sk-ant-", StringComparison.Ordinal)))
                    throw new ShellException("API kaliti noto'g'ri ko'rinishda (sk-ant-… bilan boshlanadi).");
                var path = Opt(args, "knowledgePath")?.Trim();
                if (path is { Length: > MaxPathLength }) throw new ShellException("Papka yo'li juda uzun.");
                await a.SaveAiAsync(key, path, ct);
                return a.GetIntegrations();
            }
            case "ai.ask":
            {
                var conversation = Str(args, "conversation");
                if (!ConversationId.IsMatch(conversation)) throw new ShellException("Suhbat ID si noto'g'ri.");
                var message = Str(args, "message").Trim();
                if (message.Length == 0) throw new ShellException("Savol bo'sh.");
                if (message.Length > MaxQuestionLength) throw new ShellException("Savol juda uzun.");
                var b = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number
                    ? Base(args, a)
                    : null;
                return await a.AskAsync(b, conversation, message, ct);
            }
            case "ai.reset":
            {
                var conversation = Str(args, "conversation");
                if (!ConversationId.IsMatch(conversation)) throw new ShellException("Suhbat ID si noto'g'ri.");
                a.ResetChat(conversation);
                return null;
            }
            case "telegram.save":
            {
                var token = Opt(args, "token");
                if (token is { Length: > 0 } && !IshonchCore.Telegram.TelegramClient.IsValidToken(token.Trim()))
                    throw new ShellException("Bot tokeni noto'g'ri ko'rinishda (masalan 123456789:AA…).");
                var chat = Str(args, "chatId").Trim();
                if (chat.Length > 64) throw new ShellException("Chat ID juda uzun.");
                a.SaveTelegram(token?.Trim(), chat);
                return a.GetIntegrations();
            }
            case "telegram.test":
                return await a.TestTelegramAsync(ct);
            case "telegram.send":
            {
                var title = Str(args, "title").Trim();
                var body = Str(args, "text").Trim();
                if (body.Length == 0) throw new ShellException("Xabar bo'sh.");
                if (title.Length > 200 || body.Length > 20_000) throw new ShellException("Xabar juda uzun.");
                var tsv = Opt(args, "tsv");
                if (tsv is { Length: > MaxCopyLength }) throw new ShellException("Jadval juda katta.");
                await a.SendTelegramAsync(title, body, tsv, ct);
                return null;
            }
            case "import.bank":
                return await a.PreviewBankImportAsync(Base(args, a), File(args), ct);
            case "epos.receipts":
                return a.ListEposReceipts();
            case "epos.import":
                return new { message = await a.ImportEposAsync(ct) };
            case "epos.refund":
            {
                var id = Str(args, "id");
                if (id.Length is 0 or > 100) throw new ShellException("Chek tanlanmagan.");
                return new { message = await a.RefundEposAsync(id, ct) };
            }
            case "unsellable.list":
                return a.ListUnsellable();
            case "unsellable.remove":
            {
                if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                    throw new ShellException("Kodlar tanlanmagan.");
                var keys = new List<UnsellableKeyDto>();
                foreach (var it in items.EnumerateArray())
                {
                    if (it.ValueKind != JsonValueKind.Object) throw new ShellException("Kod noto'g'ri.");
                    var code = Str(it, "code");
                    if (code.Length is 0 or > 500) throw new ShellException("Kod noto'g'ri.");
                    keys.Add(new UnsellableKeyDto(Str(it, "inn"), Str(it, "db"), code));
                }
                if (keys.Count is 0 or > 20_000) throw new ShellException("Kodlar soni noto'g'ri.");
                a.RemoveUnsellable(keys);
                return null;
            }
            case "import.bankCreate":
            {
                var b = Base(args, a);
                var file = File(args);
                if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("lines", out var arr) || arr.ValueKind != JsonValueKind.Array)
                    throw new ShellException("To'lovlar tanlanmagan.");
                var lines = new List<int>();
                foreach (var el in arr.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var n) || n < 0) throw new ShellException("To'lov raqami noto'g'ri.");
                    lines.Add(n);
                }
                if (lines.Count == 0) throw new ShellException("To'lovlar tanlanmagan.");
                if (lines.Count > IshonchCore.Import.BankDocumentWriter.MaxLines) throw new ShellException("Bir martada ko'pi bilan 500 ta hujjat.");
                return await a.CreateBankDocumentsAsync(b, file, lines.Distinct().ToList(), ct);
            }
            case "checks.run":
                return await a.RunChecksAsync(Base(args, a), Date(args, "date"), ct);
            case "checks.batchInfo":
                return a.GetBatchInfo();
            case "checks.batch":
                return await a.RunBatchChecksAsync(Date(args, "date"), ct);
            case "checks.cancel":
                a.CancelBatchChecks();
                return null;
            case "checks.export":
                return a.ExportBatchChecks();
            case "act.parties":
                return await a.ActPartiesAsync(Base(args, a), Date(args, "date"), ct);
            case "act.run":
            case "act.save":
            {
                var b = Base(args, a);
                var period = new Period(Date(args, "from"), Date(args, "to"));
                period.Validate();
                var party = Str(args, "party").Trim();
                if (party.Length == 0) throw new ShellException("Kontragent tanlanmagan.");
                if (party.Length > MaxPartyLength) throw new ShellException("Kontragent nomi juda uzun.");
                if (method == "act.run") return await a.ActAsync(b, period, party, ct);
                return await a.SaveActAsync(b, period, party, OneOf(args, "format", DocFormats), Bool(args, "telegram"), ct);
            }
            case "import.bankCompare":
                return await a.CompareBankAsync(Base(args, a), File(args), ct);
            case "import.esfCompare":
            {
                var b = Base(args, a);
                var name = Str(args, "fileName");
                if (name.Length is 0 or > 200) throw new ShellException("Fayl nomi noto'g'ri.");
                var period = new Period(Date(args, "from"), Date(args, "to"));
                period.Validate();
                return await a.CompareEsfAsync(b, File(args), name, period, ct);
            }
            case "journal.list":
                return a.Journal(200);
            case "telegram.digest":
            {
                var time = Str(args, "time").Trim();
                if (time.Length > 0 && !TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    throw new ShellException("Vaqt noto'g'ri (kutilgan: 08:30).");
                a.SaveDigest(time, Bool(args, "weekdaysOnly"));
                return a.GetIntegrations();
            }
            case "telegram.digestNow":
                return await a.SendDigestNowAsync(ct);
            case "reminders.list":
                return a.GetReminders();
            case "reminders.save":
            {
                if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("reminder", out var rem) || rem.ValueKind != JsonValueKind.Object)
                    throw new ShellException("Eslatma ko'rsatilmagan.");
                IshonchCore.Planner.Reminder r;
                try { r = rem.Deserialize<IshonchCore.Planner.Reminder>(Json) ?? throw new ShellException("Eslatma o'qilmadi."); }
                catch (JsonException) { throw new ShellException("Eslatma o'qilmadi."); }
                r.Title = (r.Title ?? "").Trim();
                r.Note = (r.Note ?? "").Trim();
                if (r.Validate() is { } err) throw new ShellException(err);
                if (r.Id is { Length: > 40 }) throw new ShellException("ID noto'g'ri.");
                return a.SaveReminder(r);
            }
            case "reminders.remove":
                return a.RemoveReminder(Str(args, "id"));
            case "letters.save":
            {
                var b = Base(args, a);
                var kind = Str(args, "kind");
                if (!IshonchCore.Office.DebtLetters.Kinds.Contains(kind)) throw new ShellException("Xat turi noto'g'ri.");
                var min = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("minAmount", out var m) && m.ValueKind == JsonValueKind.Number && m.TryGetDecimal(out var v) ? v : 0m;
                if (min < 0 || min > 1_000_000_000_000m) throw new ShellException("Summa chegarasi noto'g'ri.");
                return await a.SaveDebtLettersAsync(b, Date(args, "date"), kind, min, ct);
            }
            case "mcp.info":
                return a.GetMcpInfo();
            case "mcp.connectClaude":
                return new TelegramTestDto(true, a.ConnectClaudeDesktop());
            case "rates.get":
                return await a.RatesAsync(ct);
            case "multiOsv.bases":
                return a.MultiOsvBases();
            case "multiOsv.run":
            {
                var period = new Period(Date(args, "from"), Date(args, "to"));
                period.Validate();
                var kind = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("kind", out var kk) && kk.GetString() is "vedomost" or "material" or "dtkt" ? kk.GetString()! : "osv";
                var account = kind is "vedomost" or "dtkt" ? "" : Str(args, "account").Trim();
                if (kind is not ("vedomost" or "dtkt") && !IshonchCore.Reports.AccountOsv.IsValidAccount(account)) throw new ShellException("Hisob kodi noto'g'ri (masalan 2900 yoki 4010).");
                var ids = Ints(args, "ids");
                if (ids.Count is 0 or > 500) throw new ShellException("Bazalar tanlanmagan.");
                return await a.RunMultiOsvAsync(ids, period, account, kind, ct);
            }
            case "multiOsv.cancel":
                a.CancelMultiOsv();
                return null;
            case "bankPost.run":
            {
                var b = Base(args, a);
                var period = new Period(Date(args, "from"), Date(args, "to"));
                period.Validate();
                return await a.BankPostAsync(b, period, Ids(args), ct);
            }
            case "bankPost.rules":
                a.OpenBankRules();
                return null;
            case "purchase.warehouses":
                return await a.PurchaseWarehousesAsync(Base(args, a), ct);
            case "purchase.run":
            {
                var b = Base(args, a);
                var period = new Period(Date(args, "from"), Date(args, "to"));
                period.Validate();
                var months = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("months", out var mEl) && mEl.ValueKind == JsonValueKind.Number && mEl.TryGetInt32(out var mv) ? mv : 3;
                var o = new PurchaseOptionsDto(Str(args, "marked").Trim(), Str(args, "unmarked").Trim(), Str(args, "furniture").Trim(),
                    Str(args, "division").Trim(), Str(args, "words"), months);
                if (o.Words.Length > 2000) throw new ShellException("Mebel so'zlari juda uzun.");
                return await a.PurchaseFillAsync(b, period, o, Ids(args), ct);
            }
            case "automation.cancel":
                a.CancelDocJob();
                return null;
            case "write.set":
                a.SetAllowWrite(Bool(args, "allow"));
                return a.GetIntegrations();
            default:
                throw new ShellException($"Noma'lum buyruq: {method}");
        }
    }

    static BaseEntry Base(JsonElement args, IShellActions a)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("id", out var el)
            || el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var id))
            throw new ShellException("Baza ko'rsatilmagan.");
        return a.FindBase(id) ?? throw new ShellException("Baza topilmadi — ro'yxatni qayta yuklang.");
    }

    static List<int> Ints(JsonElement args, string name)
    {
        var list = new List<int>();
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var n) || n <= 0) throw new ShellException("Ro'yxatda noto'g'ri qiymat.");
            list.Add(n);
        }
        return list;
    }

    /// <summary>1C hujjat GUID lari (bajarish uchun); «ids» yo'q yoki null — tekshirish (null qaytadi).</summary>
    static List<string>? Ids(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("ids", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<string>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.String || !Guid.TryParse(el.GetString(), out var g)) throw new ShellException("Hujjat ID si noto'g'ri.");
            list.Add(g.ToString("D"));
        }
        if (list.Count > IshonchCore.Automation.DocAutomation.MaxIds) throw new ShellException("Hujjatlar juda ko'p.");
        return list.Distinct().ToList();
    }

    static string Str(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? ""
            : "";

    static byte[] File(JsonElement args)
    {
        byte[] file;
        try { file = Convert.FromBase64String(Str(args, "content")); }
        catch (FormatException) { throw new ShellException("Fayl o'qilmadi."); }
        if (file.Length == 0) throw new ShellException("Fayl bo'sh.");
        if (file.Length > IshonchCore.Import.BankStatementParser.MaxFileBytes) throw new ShellException("Fayl juda katta (20 MB dan ortiq).");
        return file;
    }

    /// <summary>Maydon yo'q yoki null — null; aks holda matn ("" ham bo'lishi mumkin).</summary>
    static string? Opt(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    static bool Bool(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.True;

    static DateOnly Date(JsonElement args, string name) =>
        DateOnly.TryParseExact(Str(args, name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : throw new ShellException("Sana noto'g'ri (kutilgan: YYYY-MM-DD).");

    static string OneOf(JsonElement args, string name, IReadOnlySet<string> allowed)
    {
        var v = Str(args, name);
        return allowed.Contains(v) ? v : throw new ShellException($"Noma'lum amal: {v}");
    }
}

/// <summary>Foydalanuvchiga ko'rsatiladigan kutilgan xato (noto'g'ri so'rov, topilmagan baza).</summary>
public sealed class ShellException(string message) : Exception(message);
