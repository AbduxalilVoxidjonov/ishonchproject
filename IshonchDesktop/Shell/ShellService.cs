using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Anthropic;
using Anthropic.Exceptions;
using IshonchCore.Ai;
using IshonchCore.Audit;
using IshonchCore.Checks;
using IshonchCore.Office;
using IshonchCore.Import;
using IshonchCore.Knowledge;
using IshonchCore.OneC;
using IshonchCore.OneC.Com;
using IshonchCore.Reports;
using IshonchCore.Telegram;
using IshonchDesktop.Models;

namespace IshonchDesktop.Shell;

/// <summary>
/// Interfeys (shell-ui) buyruqlarining platformaga bog'liq bo'lmagan qismi: 1C ulanishlari (OData; Windows da COM ham),
/// hisobotlar, tekshiruvlar, akt sverka, AI, Telegram, eslatmalar, MCP. Windows da — <see cref="ShellHost"/> (WebView2),
/// macOS da — IshonchMac (WKWebView) ichida ishlaydi. Platforma faqat quyidagi abstrakt metodlarni beradi.
/// </summary>
public abstract partial class ShellService : IShellActions, IshonchCore.Ai.IMcpHost, IDisposable
{
    protected readonly BaseStore store;
    protected readonly Settings settings;
    protected int? selectedId;
    protected UpdateDto update = new(false, null);

    protected ShellService(BaseStore store, Settings settings)
    {
        this.store = store;
        this.settings = settings;
    }

    /// <summary>Sahifaga hodisa yuborish.</summary>
    protected abstract void Post(string name, object? data);

    /// <summary>Ishni UI oqimida bajaradi (1C ulanishlari lug'ati shu oqimga tegishli).</summary>
    protected abstract Task<T> OnUi<T>(Func<Task<T>> f);

    /// <summary>Amalni UI oqimida bajaradi (allaqachon shu oqimda bo'lsa — darhol).</summary>
    protected abstract void RunOnUi(Action a);

    /// <summary>Saqlangan faylni papkada ko'rsatish (Windows: Explorer, macOS: Finder).</summary>
    protected abstract void Reveal(string path);

    public int? SelectedId => selectedId;
    public UpdateDto Update
    {
        get => update with { HasToken = !string.IsNullOrEmpty(settings.UpdateTokenProtected) };
        set => update = value;
    }

    /// <summary>Fon ishlari: daqiqalik taymer, MCP server, bilimlar bazasini oldindan yuklash.</summary>
    public void Start()
    {
        minuteTimer = new System.Threading.Timer(_ => RunOnUi(MinuteTick), null, 60_000, 60_000);
        StartMcp();
        // COM ni oldindan tayyorlash: 1C platformasi topiladi, tanlangan baza ulanadi — birinchi so'rovda kutib o'tirilmaydi
        if (ComSupported)
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1500);
                    ComStatus();
                    await OnUi(async () =>
                    {
                        if (selectedId is int sid && FindBase(sid) is { } b && Prefs(b)?.User is { Length: > 0 } && Password(b) is not null
                            && Prefs(b)?.Mode != "odata" && Prefs(b)?.Mode != "web")
                            await Connect(b).Reports.PlanAsync();
                        return true;
                    });
                }
                catch (Exception e) { Log.Error("COM ni oldindan tayyorlash", e); }
            });
        if (settings.KnowledgePath.Length > 0)
            _ = Task.Run(async () =>
            {
                try { await KnowledgeAsync(CancellationToken.None); }
                catch (Exception e) { Log.Error("Bilimlar bazasini yuklash", e); }
            });
    }

    public virtual void Dispose()
    {
        minuteTimer?.Dispose();
        mcpStop.Cancel();
        batchCts?.Cancel();
        DropAllClients();
        GC.SuppressFinalize(this);
    }

    // ---- IShellActions -------------------------------------------------------------------------

    public ShellStateDto GetState()
    {
        var pins = settings.PinnedBases;
        return new ShellStateDto(
            new AppDto(AppInfo.DisplayName, AppInfo.Text, AppInfo.SupportPhone, AppInfo.SupportTelegram, Paths.AppData, OperatingSystem.IsWindows() ? "windows" : "mac", FullUi),
            store.Bases.Select(b => ShellProtocol.ToDto(b, pins)).ToList(),
            selectedId is int id && store.Bases.Any(b => b.Id == id) ? id : null,
            Update);
    }

    public BaseEntry? FindBase(int id) => store.Bases.FirstOrDefault(b => b.Id == id);

    public virtual void SelectBase(BaseEntry b) => selectedId = b.Id;
    public virtual void ClearSelection() => selectedId = null;

    public void SetPinned(BaseEntry b, bool pinned)
    {
        settings.SetPinned(b, pinned);
        settings.Save();
        Post("state.changed", GetState());
    }

    public abstract void OpenForBase(BaseEntry b, string action);
    public abstract void OpenApp(string target);

    public void ReloadBases()
    {
        store.Load();
        Post("state.changed", GetState());
    }

    public abstract void OpenBasesFile();
    public abstract void CheckUpdates();
    public abstract void InstallUpdate();
    public virtual void SetUpdateToken(string token) { }
    public abstract void Help(string action);
    public abstract void Copy(string text);

    // ---- 1C (OData) va hisobotlar ----------------------------------------------------------------

    internal static readonly byte[] Entropy = "Ishonch.OneC.v1"u8.ToArray();

    /// <summary>«Eslab qolinmagan» parollar — faqat dastur yopilguncha xotirada.</summary>
    readonly Dictionary<string, string> sessionPasswords = new();
    /// <summary>Bazaga ulanish: OData klienti (import/AI so'rovlari), hisobotlar manbai (COM yoki OData) va COM worker.</summary>
    sealed class BaseConnection(string sig, ODataClient client, AccountingReports reports, ComWorkerRunner? runner, string mode) : IDisposable
    {
        public string Sig => sig;
        public ODataClient Client => client;
        public AccountingReports Reports => reports;
        public ComWorkerRunner? Runner => runner;
        public string Mode => mode;
        public void Dispose() { if (runner is not null && !Unmarked.UnmarkedComRunner.Forget(runner)) runner.Dispose(); client.Dispose(); }
    }

    /// <summary>Har baza uchun bitta ulanish (login/parol/rejim o'zgarsa yangilanadi).</summary>
    readonly Dictionary<string, BaseConnection> clients = new();

    OneCPrefs? Prefs(BaseEntry b) => settings.OneCByBase.TryGetValue(b.ProfileKey, out var p) ? p : null;

    string? Password(BaseEntry b)
    {
        if (sessionPasswords.TryGetValue(b.ProfileKey, out var s)) return s;
        if (Prefs(b)?.PasswordProtected is not { Length: > 0 } enc) return null;
        return Unprotect(enc, Entropy); // boshqa foydalanuvchida shifrlangan bo'lsa — null
    }

    /// <summary>1C veb-oynasiga avtomatik kirish uchun saqlangan login va parol (yo'q bo'lsa null). Hech qayerga yozilmaydi.</summary>
    public (string User, string Password)? SavedLogin(BaseEntry b) =>
        Prefs(b)?.User is { Length: > 0 } user && Password(b) is { Length: > 0 } password ? (user, password) : null;

    public OneCInfoDto GetOneC(BaseEntry b)
    {
        string url;
        try { url = new OneCConnection(b.Url, "", "").ODataRoot.ToString(); }
        catch (OneCException e) { url = e.Message; }
        var p = Prefs(b);
        string status;
        try { status = ComStatus(); }
        catch (Exception e) { status = "1C platformasini tekshirib bo'lmadi: " + e.Message; }
        return new OneCInfoDto(url, p?.User ?? "", Password(b) is not null, p?.PasswordProtected is not null, CanRemember: true,
            p?.Mode ?? "auto", p?.ComServer is { Length: > 0 } cs ? cs : b.Server, p?.ComBase is { Length: > 0 } cb ? cb : b.Db, status);
    }

    public void SaveOneC(BaseEntry b, string user, string? password, bool remember, string mode, string comServer, string comBase)
    {
        var p = Prefs(b) ?? (settings.OneCByBase[b.ProfileKey] = new OneCPrefs());
        p.User = user;
        p.Mode = mode;
        // Baza manzilidagi bilan bir xil bo'lsa — saqlanmaydi (manzil o'zgarsa birga o'zgaradi)
        p.ComServer = comServer == b.Server ? "" : comServer;
        p.ComBase = comBase == b.Db ? "" : comBase;
        if (password is not null) sessionPasswords[b.ProfileKey] = password;
        var current = Password(b);
        p.PasswordProtected = remember && current is not null
            ? Protect(current, Entropy)
            : null;
        settings.Save();
        DropClient(b);
    }

    public int ApplyCommonLogin(IReadOnlyList<int> ids, string user, string password)
    {
        var n = 0;
        foreach (var id in ids.Distinct())
        {
            if (FindBase(id) is not { } b) continue;
            var p = Prefs(b) ?? (settings.OneCByBase[b.ProfileKey] = new OneCPrefs());
            p.User = user;
            p.Mode = "com";
            sessionPasswords[b.ProfileKey] = password;
            p.PasswordProtected = Protect(password, Entropy);
            DropClient(b);
            n++;
        }
        settings.Save();
        journal.Append("settings", "", $"Umumiy 1C login {n} ta bazaga qo'llandi (COM)", "done");
        return n;
    }

    void DropClient(BaseEntry b)
    {
        if (clients.Remove(b.ProfileKey, out var c)) c.Dispose();
    }

    BaseConnection Connect(BaseEntry b)
    {
        var p = Prefs(b);
        var user = p?.User ?? "";
        var password = Password(b);
        var mode = p?.Mode is { Length: > 0 } m ? m : "auto";
        // «1C oynasi orqali»: tanlangan bo'lsa yoki avtomatik rejimda login saqlanmagan bo'lsa (admin/OData/platforma kerak emas)
        if (mode == "web" || (mode == "auto" && (user.Length == 0 || password is null) && WebReports(b) is not null))
        {
            var web = WebReports(b) ?? throw new ShellException("«1C oynasi orqali» rejimi bu kompyuterda ishlamaydi.");
            const string webSig = "web";
            if (clients.TryGetValue(b.ProfileKey, out var cached) && cached.Sig == webSig) return cached;
            DropClient(b);
            var wc = new BaseConnection(webSig, new ODataClient(new OneCConnection(b.Url, "", "")), new AccountingReports(new WebClientAccountingData(web)), null, "web");
            clients[b.ProfileKey] = wc;
            return wc;
        }
        if (user.Length == 0 || password is null)
            throw new ShellException("Bu baza uchun 1C login va parol kiritilmagan (Hisobotlar → «1C ulanish»).");
        var server = p?.ComServer is { Length: > 0 } cs ? cs : b.Server;
        var db = p?.ComBase is { Length: > 0 } cb ? cb : b.Db;
        var sig = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", b.Url, user, password, mode, server, db))));
        if (clients.TryGetValue(b.ProfileKey, out var existing) && existing.Sig == sig) return existing;
        DropClient(b);

        var client = new ODataClient(new OneCConnection(b.Url, user, password), timeout: TimeSpan.FromMinutes(3));
        ComWorkerRunner? runner = null;
        IAccountingData data;
        // COM yo'q platformada (macOS) — doim OData
        if (mode == "odata" || !ComSupported) data = new ODataAccountingData(client);
        else
        {
            var queries = CreateComQueries(b, p, server, db, user, password, out runner);
            var com = new ComAccountingData(queries);
            data = mode == "com" ? com : new FallbackAccountingData(com, () => new ODataAccountingData(client));
        }
        var c = new BaseConnection(sig, client, new AccountingReports(data), runner, mode);
        clients[b.ProfileKey] = c;
        return c;
    }

    AccountingReports Reports(BaseEntry b) => Connect(b).Reports;

    // ---- 1C litsenziyalarini tejash: bir vaqtda ochiq COM ulanishlar soni va bo'sh turganlarni yopish ----

    /// <summary>Bir vaqtda ochiq COM ulanishlar: 4 ta (operativ xotira 6 GB dan kam bo'lsa — 2 ta).</summary>
    static int MaxOpenCom => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < 6L * 1024 * 1024 * 1024 ? 2 : 4;

    /// <summary>Bo'sh turgan COM ulanish shuncha vaqtdan keyin yopiladi (1C litsenziyasi bo'shaydi).</summary>
    static readonly TimeSpan ComIdle = TimeSpan.FromHours(6);

    System.Threading.Timer? minuteTimer;

    /// <summary>Har daqiqa (UI oqimida): bo'sh COM ulanishlarni yopish, dayjest va eslatmalar.</summary>
    void MinuteTick()
    {
        _ = DigestIfDueAsync();
        _ = RemindIfDueAsync();
        foreach (var (key, c) in clients.ToList())
            if (c.Runner is { IsOpen: true, IsBusy: false } r && DateTime.Now - r.LastUsed > ComIdle && r.CloseIfIdle())
                Log.Write($"COM: {key} — {ComIdle.TotalMinutes:0} daqiqa ishlatilmadi, 1C dan uzildi");
    }

    /// <summary>Yangi COM ulanishdan oldin: limitga yetgan bo'lsa — eng uzoq ishlatilmagan bo'sh ulanish yopiladi.</summary>
    protected void MakeRoomForCom(string forKey)
    {
        var open = clients.Where(kv => kv.Key != forKey && kv.Value.Runner is { IsOpen: true }).ToList();
        foreach (var (key, c) in open.Where(kv => !kv.Value.Runner!.IsBusy).OrderBy(kv => kv.Value.Runner!.LastUsed).Take(Math.Max(0, open.Count - MaxOpenCom + 1)))
            if (c.Runner!.CloseIfIdle()) Log.Write($"COM: {key} yopildi (bir vaqtda {MaxOpenCom} tadan ko'p ulanish ochilmaydi)");
    }

    /// <summary>1C «litsenziya yo'q» dedi: o'zimizning boshqa bo'sh ulanishlarimizni yopamiz. Nechtasi yopilgani.</summary>
    protected int FreeIdleCom(string except)
    {
        var n = 0;
        foreach (var (key, c) in clients.ToList())
            if (key != except && c.Runner is { IsOpen: true, IsBusy: false } r && r.CloseIfIdle()) n++;
        if (n > 0) Log.Write($"COM: litsenziya yetmadi — o'zimizning {n} ta bo'sh ulanish yopildi");
        return n;
    }

    internal static ComCandidate? Remembered(OneCPrefs? p) =>
        p is null || (p.ComProgId is not { Length: > 0 } && p.ComDll is not { Length: > 0 }) ? null
            : new ComCandidate("oldin ishlagan", p.ComIs64, p.ComProgId ?? "", p.ComDll ?? "", Version.TryParse(p.ComVersion, out var v) ? v : null);

    /// <summary>Ishlagan COM nomzodini baza sozlamasiga yozadi (keyingi ulanish tezroq bo'ladi).</summary>
    protected void Remember(BaseEntry b, ComCandidate c)
    {
        void Save()
        {
            var p = Prefs(b);
            if (p is null || (p.ComProgId == c.ProgId && p.ComDll == c.Dll && p.ComIs64 == c.Is64)) return;
            p.ComProgId = c.ProgId; p.ComDll = c.Dll; p.ComIs64 = c.Is64; p.ComVersion = c.Version?.ToString();
            settings.Save();
            Log.Write($"COM: {b.ProfileKey} uchun ishlagan nomzod eslab qolindi — {c.Label}");
        }
        try { RunOnUi(Save); }
        catch (Exception e) when (e is InvalidOperationException or IOException) { /* keyingi safar */ }
    }

    public async Task<OneCTestDto> TestOneCAsync(BaseEntry b, CancellationToken ct)
    {
        var c = Connect(b);
        if (c.Mode == "web")
        {
            try
            {
                var today = DateOnly.FromDateTime(DateTime.Today);
                var rows = await c.Reports.Data.TurnoversAsync(new Period(new DateOnly(today.Year, today.Month, 1), today), ct);
                return new OneCTestDto(true, $"1C oynasi orqali ulandi: ОСВ dan {rows.Count} ta hisob o'qildi.", rows.Count);
            }
            catch (Exception e) when (e is ReportException or ShellException or OneCException or TimeoutException)
            {
                return new OneCTestDto(false, "1C oynasi: " + e.Message, 0);
            }
        }
        var lines = new List<string>();
        bool? comOk = null, odataOk = null;
        var objects = 0;

        if (c.Mode != "odata" && ComSupported)
        {
            if (c.Runner is null) { comOk = false; lines.Add("COM: " + ComStatus()); }
            else
            {
                try
                {
                    var regs = await c.Runner.AccountingRegistersAsync(ct);
                    var reg = regs.FirstOrDefault(r => r.Contains("Хозрасчет", StringComparison.OrdinalIgnoreCase)) ?? regs.FirstOrDefault() ?? "(registr yo'q)";
                    comOk = true;
                    lines.Add($"COM ulandi: {c.Runner.ConnectedWith}. Hisobotlar uchun: {reg}.");
                    if (c.Runner.Attempts.Count > 1) lines.Add("Sinalgan: " + string.Join("; ", c.Runner.Attempts) + ".");
                }
                catch (Exception e) when (e is ComNotAvailableException or OneCException)
                {
                    comOk = false;
                    lines.Add("COM ishlamadi: " + e.Message);
                }
            }
        }
        if (c.Mode != "com")
        {
            try
            {
                var src = await new ODataAccountingData(c.Client).SourceAsync(ct);
                objects = (await c.Client.GetEntitySetsAsync(ct)).Count;
                odataOk = true;
                lines.Add($"OData ulandi: {objects} ta obyekt. Hisobotlar uchun: {src.Register}.");
            }
            catch (Exception e) when (e is OneCException or ReportException)
            {
                odataOk = false;
                lines.Add("OData: " + e.Message);
            }
        }
        var ok = !ComSupported ? odataOk == true : c.Mode switch { "com" => comOk == true, "odata" => odataOk == true, _ => comOk == true || odataOk == true };
        if (c.Mode == "auto") lines.Add(comOk == true ? "Hisobotlar COM orqali olinadi." : odataOk == true ? "Hisobotlar OData orqali olinadi." : "");
        return new OneCTestDto(ok, string.Join(" ", lines.Where(l => l.Length > 0)), objects);
    }

    // ---- platformaga bog'liq 1C COM --------------------------------------------------------------

    /// <summary>«1C oynasi orqali» hisobotlar manbai (ochiq 1C veb-oynasi); null — bu platformada yo'q.</summary>
    protected virtual IOneCWebReports? WebReports(BaseEntry b) => null;

    /// <summary>Bu kompyuterda 1C COM ishlatsa bo'ladimi (faqat Windows).</summary>
    protected virtual bool ComSupported => false;

    /// <summary>To'liq ko'rinish (sinov nusxasi) yoki reliz ko'rinishi — bo'limlarni shell-ui o'zi yashiradi.</summary>
    protected virtual bool FullUi => true;

    /// <summary>1C platformasi va COM holati (foydalanuvchiga matn).</summary>
    protected virtual string ComStatus() => "1C COM faqat Windows da ishlaydi — bu kompyuterda OData (veb-server) orqali ulaniladi.";

    /// <summary>COM so'rov bajaruvchi (Windows: worker jarayoni). runner — boshqariladigan COM worker (bo'lsa).</summary>
    protected virtual IOneCQueryRunner CreateComQueries(BaseEntry b, OneCPrefs? p, string server, string db, string user, string password, out ComWorkerRunner? runner)
    {
        runner = null;
        return new ComUnavailableRunner(ComStatus());
    }

    public virtual Task<KeyPasswordsDto> ListKeyPasswordsAsync(CancellationToken ct) => Task.FromResult(new KeyPasswordsDto([], "Faqat Windows da."));
    public virtual void SaveKeyPassword(string serial, string password) { }
    public virtual void RemoveKeyPassword(string serial) { }
    public virtual void SetKeyActive(string serial, bool active) { }

    public virtual Task<OneCTestDto> RegisterComAsync(CancellationToken ct) =>
        throw new ShellException("COM ni ro'yxatdan o'tkazish faqat Windows da.");

    /// <summary>Barcha 1C ulanishlarini yopadi (masalan COM qayta ro'yxatdan o'tgach).</summary>
    protected void DropAllClients()
    {
        foreach (var c in clients.Values) c.Dispose();
        clients.Clear();
    }

    // ---- maxfiy qiymatlar (Windows: DPAPI; macOS: Keychain) ----------------------------------------

    /// <summary>Matnni shu foydalanuvchiga shifrlaydi (natija — settings.json ga yoziladigan matn).</summary>
    protected abstract string Protect(string plain, byte[] entropy);

    /// <summary>Ochadi; ochib bo'lmasa (boshqa foydalanuvchi/kompyuter) — null.</summary>
    protected abstract string? Unprotect(string? enc, byte[] entropy);

    static readonly byte[] AiEntropy = "Ishonch.Ai.v1"u8.ToArray();
    static readonly byte[] TgEntropy = "Ishonch.Telegram.v1"u8.ToArray();

    // ---- integratsiyalar -------------------------------------------------------------------------

    volatile KnowledgeBase? knowledge;
    volatile string? knowledgeLoadedFrom;

    public IntegrationsDto GetIntegrations() => new(
        Unprotect(settings.AiKeyProtected, AiEntropy) is not null,
        settings.KnowledgePath,
        knowledgeLoadedFrom == settings.KnowledgePath ? knowledge?.FileCount ?? 0 : 0,
        Unprotect(settings.TelegramTokenProtected, TgEntropy) is not null,
        settings.TelegramChatId,
        settings.AllowWrite,
        settings.DigestTime,
        settings.DigestWeekdaysOnly);

    public async Task SaveAiAsync(string? apiKey, string? knowledgePath, CancellationToken ct)
    {
        if (apiKey is not null)
        {
            settings.AiKeyProtected = apiKey.Length == 0 ? null : Protect(apiKey.Trim(), AiEntropy);
            chats.Clear(); // yangi kalit — yangi suhbatlar
            chatOrder.Clear();
        }
        if (knowledgePath is not null)
        {
            if (knowledgePath.Length > 0 && !Directory.Exists(knowledgePath))
                throw new ShellException("Bilimlar bazasi papkasi topilmadi: " + knowledgePath);
            settings.KnowledgePath = knowledgePath;
            lock (knowledgeGate)
            {
                knowledge = null;
                knowledgeLoadedFrom = null;
                knowledgeTask = null;
            }
            await KnowledgeAsync(ct);
        }
        settings.Save();
    }

    readonly object knowledgeGate = new();
    Task<KnowledgeBase?>? knowledgeTask;
    string? knowledgeTaskPath;

    /// <summary>
    /// Bilimlar bazasi — bitta umumiy yuklash vazifasi (fondagi boshlang'ich yuklash va AI savoli bir vaqtda kelsa ham
    /// ikki marta yuklanmaydi). Papka o'zgarsa yoki yuklash xato bilan tugagan bo'lsa — qaytadan.
    /// </summary>
    Task<KnowledgeBase?> KnowledgeAsync(CancellationToken ct)
    {
        lock (knowledgeGate)
        {
            var path = settings.KnowledgePath;
            if (path.Length == 0 || !Directory.Exists(path)) return Task.FromResult<KnowledgeBase?>(null);
            if (knowledgeTask is null || knowledgeTaskPath != path || knowledgeTask.IsFaulted || knowledgeTask.IsCanceled)
            {
                knowledgeTaskPath = path;
                knowledgeTask = Task.Run<KnowledgeBase?>(() =>
                {
                    var kb = KnowledgeBase.Load(path);
                    knowledge = kb;
                    knowledgeLoadedFrom = path;
                    Log.Write($"Bilimlar bazasi: {kb.FileCount} fayl, {kb.ChunkCount} bo'lak ({path})");
                    return kb;
                });
            }
            return knowledgeTask.WaitAsync(ct);
        }
    }

    // ---- AI yordamchi ----------------------------------------------------------------------------

    /// <summary>Suhbatlar (sahifa bergan ID bo'yicha); baza o'zgarsa suhbat yangidan boshlanadi.</summary>
    readonly Dictionary<string, (int? BaseId, Assistant Bot)> chats = new();
    /// <summary>Suhbatlar tartibi (eng eskisi birinchi) — xotirada ko'pi bilan <see cref="MaxChats"/> ta qoladi.</summary>
    readonly List<string> chatOrder = new();
    const int MaxChats = 10;

    public async Task<AssistantReply> AskAsync(BaseEntry? b, string conversation, string message, CancellationToken ct)
    {
        var key = Unprotect(settings.AiKeyProtected, AiEntropy)
            ?? throw new ShellException("AI kaliti kiritilmagan: Yordam va sozlamalar → AI yordamchi.");
        if (!chats.TryGetValue(conversation, out var chat) || chat.BaseId != b?.Id)
        {
            ODataClient? oneC = null;
            AccountingReports? reportsForAi = null;
            if (b is not null)
            {
                try { var conn = Connect(b); oneC = conn.Client; reportsForAi = conn.Reports; }
                catch (ShellException) { /* 1C login kiritilmagan — AI faqat bilimlar bazasi bilan ishlaydi */ }
            }
            var tools = new OneCAssistantTools(oneC, await KnowledgeAsync(ct), reportsForAi);
            var ctx = new AssistantContext(b?.Firm ?? "(baza tanlanmagan)", b?.Inn ?? "", b?.Db ?? "", DateOnly.FromDateTime(DateTime.Now));
            chat = (b?.Id, new Assistant(new AnthropicClient { ApiKey = key }, tools, ctx));
            chats[conversation] = chat;
            chatOrder.Remove(conversation);
            chatOrder.Add(conversation);
            while (chatOrder.Count > MaxChats)
            {
                chats.Remove(chatOrder[0]);
                chatOrder.RemoveAt(0);
            }
        }
        try
        {
            var reply = await chat.Bot.AskAsync(message, ct);
            Log.Write($"AI: {reply.ToolCalls.Count} vosita, {reply.InputTokens}+{reply.OutputTokens} token, {reply.StopReason}");
            return reply;
        }
        catch (AnthropicUnauthorizedException) { throw new ShellException("AI kaliti noto'g'ri yoki bekor qilingan (401)."); }
        catch (AnthropicForbiddenException) { throw new ShellException("Bu kalit bilan AI dan foydalanishga ruxsat yo'q (403)."); }
        catch (AnthropicPaymentRequiredException) { throw new ShellException("Anthropic hisobida mablag' yoki limit tugagan."); }
        catch (AnthropicRateLimitException) { throw new ShellException("AI so'rovlar chegarasiga yetildi — bir daqiqadan keyin qayta urinib ko'ring."); }
        catch (Anthropic5xxException) { throw new ShellException("AI xizmati hozir band yoki ishlamayapti — birozdan keyin urinib ko'ring."); }
        catch (AnthropicIOException) { throw new ShellException("AI xizmatiga ulanib bo'lmadi — internetni tekshiring."); }
        catch (AnthropicApiException e) { throw new ShellException("AI xatosi: " + e.Message); }
    }

    public void ResetChat(string conversation)
    {
        chats.Remove(conversation);
        chatOrder.Remove(conversation);
    }

    // ---- Telegram --------------------------------------------------------------------------------

    public void SaveTelegram(string? token, string chatId)
    {
        if (token is not null) settings.TelegramTokenProtected = token.Length == 0 ? null : Protect(token, TgEntropy);
        settings.TelegramChatId = chatId;
        settings.Save();
    }

    TelegramClient Telegram() =>
        new(Unprotect(settings.TelegramTokenProtected, TgEntropy) ?? throw new ShellException("Telegram bot tokeni kiritilmagan: Yordam va sozlamalar → Telegram."));

    string ChatId() => settings.TelegramChatId is { Length: > 0 } c ? c : throw new ShellException("Telegram chat ID kiritilmagan.");

    public async Task<TelegramTestDto> TestTelegramAsync(CancellationToken ct)
    {
        using var tg = Telegram();
        var name = await tg.GetBotNameAsync(ct);
        await tg.SendTextAsync(ChatId(), $"✅ Ishonch ulandi ({AppInfo.DisplayName} {AppInfo.Text}, {Environment.MachineName}).", ct);
        return new TelegramTestDto(true, $"Ulandi: {name}. Sinov xabari yuborildi.");
    }

    public async Task SendTelegramAsync(string title, string text, string? tsv, CancellationToken ct)
    {
        using var tg = Telegram();
        var chat = ChatId();
        await tg.SendTextAsync(chat, title.Length > 0 ? title + "\n\n" + text : text, ct);
        journal.Append("telegram", "", "Telegramga yuborildi: " + (title.Length > 0 ? title : "xabar"), "done");
        if (tsv is { Length: > 0 })
        {
            var name = (title.Length > 0 ? title : "hisobot") + $" {DateTime.Now:yyyy-MM-dd HHmm}.csv";
            await tg.SendFileAsync(chat, name, Csv.FromTsv(tsv), title, ct);
        }
        Log.Write("Telegramga yuborildi: " + title);
    }

    public async Task<ReportTable> PreviewBankImportAsync(BaseEntry b, byte[] file, CancellationToken ct)
    {
        var statement = BankStatementParser.Parse(file);
        var table = await new BankImportPreview(Connect(b).Client).BuildAsync(statement, b.Inn, ct);
        Log.Write($"Bank importi (ko'rish) {b.Db}: {statement.Lines.Count} to'lov");
        return Remember(b, table);
    }

    public async Task<ReportTable> CreateBankDocumentsAsync(BaseEntry b, byte[] file, IReadOnlyList<int> lines, CancellationToken ct)
    {
        if (!settings.AllowWrite)
            throw new ShellException("1C ga yozish o'chirilgan. Yordam → Sozlamalar → «1C ga yozishga ruxsat» ni yoqing.");
        var statement = BankStatementParser.Parse(file);
        var results = await new BankDocumentWriter(Connect(b).Client).CreateDraftsAsync(statement, lines, b.Inn, ct);
        foreach (var r in results)
        {
            Log.Write($"1C ga yozish {b.Db} qator {r.Line}: {r.Status} {r.Number} {r.Message}");
            journal.Append("1c.write", BaseName(b), $"Bank to'lovi #{r.Line + 1} → qoralama {r.Number}", r.Status, r.Message ?? "");
        }
        return Remember(b, BankDocumentWriter.ToTable(statement, results));
    }

    /// <summary>E-POS cheklari (Windows: Epos/EposJournal); boshqa platformada bo'sh.</summary>
    public virtual IReadOnlyList<EposReceiptDto> ListEposReceipts() => [];

    public virtual Task<string> ImportEposAsync(CancellationToken ct) =>
        throw new ShellException("Communicator dan yuklash faqat Windows dagi Ishonch da.");

    public virtual Task<string> RefundEposAsync(string id, CancellationToken ct) =>
        throw new ShellException("Qaytarish faqat Windows dagi Ishonch da (E-POS Communicator orqali).");

    public IReadOnlyList<UnsellableDto> ListUnsellable() =>
        Marking.UnsellableStore.All()
            .Select(c => new UnsellableDto(c.Code, c.Firm, c.Inn, c.Db, c.Warehouse, c.Name, c.Product, c.Reason, c.Time.ToString("yyyy-MM-dd HH:mm")))
            .ToList();

    public void RemoveUnsellable(IReadOnlyList<UnsellableKeyDto> keys)
    {
        Marking.UnsellableStore.Remove(keys.Select(k => new Marking.UnsellableCode { Inn = k.Inn, Db = k.Db, Code = k.Code }));
        Log.Write($"Sotib bo'lmaydigan kodlardan o'chirildi: {keys.Count} ta");
    }

    public async Task<ReportTable> RunReportAsync(BaseEntry b, string kind, Period period, string? account, CancellationToken ct)
    {
        var r = Reports(b);
        var started = DateTime.Now;
        var table = kind switch
        {
            "trialBalance" => await r.TrialBalanceAsync(period, ct),
            "accountAnalysis" => await r.AccountAnalysisAsync(period, account ?? "", ct),
            "aging" => await r.DebtAgingAsync(period.To, ct),
            "sales" => await r.SalesAsync(period, ct),
            "stock" => await r.StockAsync(period.To, ct),
            "fixedAssets" => await r.FixedAssetsAsync(period.To, ct),
            "cash" => await r.DailyCashAsync(period, bank: false, ct),
            "bank" => await r.DailyCashAsync(period, bank: true, ct),
            "debts" => await r.DebtsAsync(period.To, ct),
            _ => throw new ShellException("Noma'lum hisobot: " + kind),
        };
        Log.Write($"Hisobot {kind} {b.Db} {period}: {table.Rows.Count} qator, {(DateTime.Now - started).TotalSeconds:0.0} s");
        return Remember(b, table);
    }

    // ---- tekshiruvlar, akt sverka, jurnal ---------------------------------------------------------

    readonly ActionJournal journal = new(Path.Combine(Paths.AppData, "journal.jsonl"));

    static string BaseName(BaseEntry b) => $"{b.Firm} ({b.Db})";

    /// <summary>Hujjatlar\Ishonch\&lt;bo'lim&gt; — foydalanuvchi o'zi topadigan joy.</summary>
    static string OutputFolder(string section) =>
        Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Ishonch", section)).FullName;

    string SaveFile(string section, string name, byte[] content)
    {
        var dir = OutputFolder(section);
        var path = Path.Combine(dir, ActDocument.SafeFileName(Path.GetFileNameWithoutExtension(name)) + Path.GetExtension(name));
        File.WriteAllBytes(path, content);
        try { Reveal(path); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { /* papka ochilmasa ham fayl saqlangan */ }
        return path;
    }

    public async Task<CheckReport> RunChecksAsync(BaseEntry b, DateOnly date, CancellationToken ct)
    {
        var started = DateTime.Now;
        var r = await BaseChecks.RunAsync(Reports(b), date, ct);
        Log.Write($"Tekshiruv {b.Db} {date}: {r.Errors} xato, {r.Warnings} ogoh., {(DateTime.Now - started).TotalSeconds:0.0} s");
        return r;
    }

    CancellationTokenSource? batchCts;
    IReadOnlyList<BatchCheckRow> lastBatch = [];
    readonly List<(string Firm, CheckReport Report)> lastBatchDetails = [];
    DateOnly? lastBatchDate;

    /// <summary>1C login va paroli saqlangan bazalar (hamma firmalar tekshiruvi faqat shularni oladi).</summary>
    List<BaseEntry> ReadyBases() => store.Bases.Where(b => Prefs(b)?.User is { Length: > 0 } && Password(b) is not null).ToList();

    public BatchInfoDto GetBatchInfo() =>
        new(store.Bases.Count, ReadyBases().Count, batchCts is not null, lastBatchDate?.ToString("yyyy-MM-dd"), lastBatch);

    public async Task<IReadOnlyList<BatchCheckRow>> RunBatchChecksAsync(DateOnly date, CancellationToken ct)
    {
        if (batchCts is not null) throw new ShellException("Tekshiruv allaqachon ketmoqda.");
        var ready = ReadyBases();
        if (ready.Count == 0) throw new ShellException("Hech bir baza uchun 1C login saqlanmagan. Hisobotlar → «1C ulanish» da login va parolni «eslab qolish» bilan saqlang.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        batchCts = cts;
        var details = new List<(string, CheckReport)>();
        var byKey = ready.ToDictionary(b => b.ProfileKey);
        var started = DateTime.Now;
        try
        {
            var rows = await BatchChecks.RunAsync(ready.Select(b => (b.ProfileKey, BaseName(b))).ToList(), async (key, token) =>
            {
                var b = byKey[key];
                try
                {
                    var r = await BaseChecks.RunAsync(Reports(b), date, token);
                    details.Add((BaseName(b), r));
                    return r;
                }
                finally
                {
                    // Ulanish ochiq qoladi: bir marta ulanib, hamma bo'limda ishlatiladi (bo'sh tursa idle-timer uzadi)
                }
            }, new Progress<BatchCheckRow>(row => Post("checks.progress", row)), parallel: 2, perBase: TimeSpan.FromMinutes(5), ct: cts.Token);
            lastBatch = rows;
            lastBatchDetails.Clear();
            lastBatchDetails.AddRange(details.OrderBy(d => d.Item1, StringComparer.CurrentCulture));
            lastBatchDate = date;
            var failed = rows.Count(r => r.Status == "failed");
            Log.Write($"Hamma firmalar tekshiruvi: {rows.Count} baza, {failed} ulanmadi, {(DateTime.Now - started).TotalMinutes:0.0} daq");
            journal.Append("checks.batch", "", $"Hamma firmalar tekshiruvi — {rows.Count} baza", "done",
                $"xato: {rows.Count(r => r.Status == CheckLevel.Error)}, ogohlantirish: {rows.Count(r => r.Status == CheckLevel.Warn)}, ulanmadi: {failed}");
            return rows;
        }
        finally
        {
            batchCts = null;
        }
    }

    public void CancelBatchChecks() => batchCts?.Cancel();

    public SavedFileDto ExportBatchChecks()
    {
        if (lastBatch.Count == 0 || lastBatchDate is not { } date) throw new ShellException("Avval «Hamma firmalar» tekshiruvini bajaring.");
        var name = $"Hamma firmalar tekshiruvi {date:yyyy-MM-dd}.xlsx";
        var path = SaveFile("Tekshiruv", name, BatchChecks.Excel(lastBatch, lastBatchDetails, date));
        journal.Append("export", "", "Excel: " + name, "done", path);
        return new SavedFileDto(path, Path.GetFileName(path), false);
    }

    public async Task<IReadOnlyList<string>> ActPartiesAsync(BaseEntry b, DateOnly date, CancellationToken ct)
    {
        var r = Reports(b);
        var plan = await r.PlanAsync(ct);
        var balances = await r.Data.PartyBalancesAsync(date, plan.Debts, ct);
        return balances.Where(x => x.Party.Length > 0)
            .GroupBy(x => x.Party).OrderByDescending(g => Math.Abs(g.Sum(x => x.Dr - x.Cr)))
            .Select(g => g.Key).Take(2000).ToList();
    }

    public async Task<ReportTable> ActAsync(BaseEntry b, Period period, string party, CancellationToken ct)
    {
        var t = await Reports(b).ActAsync(period, party, ct);
        // Natija jumlasida «Biz» o'rniga firma nomi
        return Remember(b, t with { Notes = t.Notes.Select(n => n.Replace(" Biz oldidagi", $" {b.Firm} oldidagi").Replace("holatiga Biz ning", $"holatiga {b.Firm} ning")).ToList() });
    }

    public async Task<SavedFileDto> SaveActAsync(BaseEntry b, Period period, string party, string format, bool telegram, CancellationToken ct)
    {
        var st = await Reports(b).StatementAsync(period, party, ct);
        var content = format == "docx" ? ActDocument.Docx(st, period, b.Firm) : ActDocument.Xlsx(st, period, b.Firm);
        var name = $"Akt sverka {party} {period.From:yyyy-MM-dd}_{period.To:yyyy-MM-dd}.{format}";
        var path = SaveFile(Path.Combine("Akt sverka", ActDocument.SafeFileName(b.Firm)), name, content);
        var sent = false;
        if (telegram)
        {
            using var tg = Telegram();
            await tg.SendFileAsync(ChatId(), Path.GetFileName(path), content, $"Akt sverka: {b.Firm} — {party}, {period}", ct);
            sent = true;
        }
        journal.Append("act", BaseName(b), $"Akt sverka: {party} ({period})", "done", path + (sent ? " · Telegramga yuborildi" : ""));
        return new SavedFileDto(path, Path.GetFileName(path), sent);
    }

    public IReadOnlyList<JournalEntry> Journal(int limit) => journal.Read(limit);

    public async Task<ReportTable> CompareBankAsync(BaseEntry b, byte[] file, CancellationToken ct)
    {
        var st = BankStatementParser.Parse(file);
        var from = st.From ?? st.Lines.Where(l => l.Date is not null).Select(l => l.Date!.Value).DefaultIfEmpty(DateOnly.FromDateTime(DateTime.Today)).Min();
        var to = st.To ?? st.Lines.Where(l => l.Date is not null).Select(l => l.Date!.Value).DefaultIfEmpty(DateOnly.FromDateTime(DateTime.Today)).Max();
        var docs = await Reports(b).Data.DocumentsAsync(new Period(from, to), "bank", ct);
        var t = Reconcile.Bank(st, b.Inn, docs);
        Log.Write($"Bank solishtiruvi {b.Db}: {st.Lines.Count} to'lov, 1C da {docs.Count} hujjat");
        return Remember(b, t);
    }

    public async Task<ReportTable> CompareEsfAsync(BaseEntry b, byte[] file, string fileName, Period period, CancellationToken ct)
    {
        var esf = EsfFileParser.Parse(file, fileName);
        var docs = await Reports(b).Data.DocumentsAsync(period, "trade", ct);
        var t = Reconcile.Esf(esf, b.Inn, docs, period);
        Log.Write($"Soliq solishtiruvi {b.Db} {period}: {esf.Count} ESF, 1C da {docs.Count} hujjat");
        return Remember(b, t);
    }

    (BaseEntry? Base, ReportTable Table)? lastReport;

    /// <summary>Sahifaga ketayotgan jadvalni eslab qoladi — «Excel» tugmasi uni qayta so'ramasdan saqlaydi.</summary>
    ReportTable Remember(BaseEntry? b, ReportTable t)
    {
        lastReport = (b, t);
        return t;
    }

    public SavedFileDto ExportLastReport()
    {
        if (lastReport is not { } last) throw new ShellException("Avval hisobotni shakllantiring.");
        var (b, t) = last;
        var name = $"{t.Title}{(b is null ? "" : " — " + b.Firm)} {DateTime.Now:yyyy-MM-dd HHmm}.xlsx";
        var path = SaveFile(Path.Combine("Hisobotlar", ActDocument.SafeFileName(b?.Firm ?? "Umumiy")), name, XlsxWriter.Write([XlsxWriter.FromReport(t, "Hisobot")]));
        journal.Append("export", b is null ? "" : BaseName(b), "Excel: " + t.Title, "done", path);
        return new SavedFileDto(path, Path.GetFileName(path), false);
    }

    public void SaveDigest(string time, bool weekdaysOnly)
    {
        settings.DigestTime = time;
        settings.DigestWeekdaysOnly = weekdaysOnly;
        settings.Save();
        journal.Append("settings", "", time.Length > 0 ? $"Kunlik Telegram dayjesti: {time}{(weekdaysOnly ? " (ish kunlari)" : "")}" : "Kunlik dayjest o'chirildi", "done");
    }

    bool digestRunning;

    /// <summary>Har daqiqa: dayjest vaqti kelgan va bugun yuborilmagan bo'lsa — yuboradi (dastur ochiq bo'lishi kerak).</summary>
    async Task DigestIfDueAsync()
    {
        if (digestRunning || batchCts is not null || settings.DigestTime.Length == 0) return;
        if (!TimeOnly.TryParseExact(settings.DigestTime, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at)) return;
        var now = DateTime.Now;
        var today = now.ToString("yyyy-MM-dd");
        if (settings.LastDigestDate == today || TimeOnly.FromDateTime(now) < at) return;
        if (settings.DigestWeekdaysOnly && now.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return;
        settings.LastDigestDate = today; // xato bo'lsa ham bugun qayta-qayta urinmaydi
        settings.Save();
        try { await SendDigestNowAsync(CancellationToken.None); }
        catch (Exception e) { Log.Error("Kunlik dayjest", e); journal.Append("telegram", "", "Kunlik dayjest yuborilmadi", "failed", e.Message); }
    }

    public async Task<TelegramTestDto> SendDigestNowAsync(CancellationToken ct)
    {
        if (digestRunning) throw new ShellException("Dayjest allaqachon tayyorlanmoqda.");
        digestRunning = true;
        try
        {
            using var tg = Telegram();
            var chat = ChatId();
            var date = DateOnly.FromDateTime(DateTime.Today);
            var rows = await RunBatchChecksAsync(date, ct);
            var text = DigestText(rows, date);
            await tg.SendTextAsync(chat, text, ct);
            await tg.SendFileAsync(chat, $"Hamma firmalar tekshiruvi {date:yyyy-MM-dd}.xlsx", BatchChecks.Excel(lastBatch, lastBatchDetails, date), "Batafsil — har firma alohida varaqda", ct);
            journal.Append("telegram", "", $"Kunlik dayjest yuborildi — {rows.Count} baza", "done");
            return new TelegramTestDto(true, $"Yuborildi: {rows.Count} baza.");
        }
        finally
        {
            digestRunning = false;
        }
    }

    /// <summary>Dayjest matni: jami holat va muammoli firmalar (ko'pi bilan 15 ta).</summary>
    internal static string DigestText(IReadOnlyList<BatchCheckRow> rows, DateOnly date)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"📋 Hamma firmalar tekshiruvi — {date:dd.MM.yyyy}");
        sb.AppendLine($"Jami: {rows.Count} baza · xato: {rows.Count(r => r.Status == CheckLevel.Error)} · ogohlantirish: {rows.Count(r => r.Status == CheckLevel.Warn)} · " +
                      $"joyida: {rows.Count(r => r.Status == CheckLevel.Ok)} · ulanmadi: {rows.Count(r => r.Status == "failed")}");
        var bad = rows.Where(r => r.Status is CheckLevel.Error or "failed").OrderBy(r => r.Status == "failed").ThenByDescending(r => r.Errors).Take(15).ToList();
        if (bad.Count > 0)
        {
            sb.AppendLine();
            foreach (var r in bad)
                sb.AppendLine(r.Status == "failed" ? $"⚪ {r.Firm}: ulanmadi — {r.Error}" : $"🔴 {r.Firm}: {r.TopIssue}{(r.Errors > 1 ? $" (+{r.Errors - 1})" : "")}");
        }
        return sb.ToString().TrimEnd();
    }

    // ---- eslatmalar va kurslar ----

    RemindersDto RemindersState()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var up = IshonchCore.Planner.ReminderPlanner.Upcoming(settings.Reminders, today)
            .Select(u => new UpcomingDto(u.Reminder.Id, u.Reminder.Title, u.Due.ToString("yyyy-MM-dd"), u.DaysLeft, u.Reminder.Note)).ToList();
        return new RemindersDto(settings.Reminders, up);
    }

    public RemindersDto GetReminders() => RemindersState();

    public RemindersDto SaveReminder(IshonchCore.Planner.Reminder r)
    {
        if (string.IsNullOrEmpty(r.Id)) r.Id = Guid.NewGuid().ToString("N")[..12];
        var i = settings.Reminders.FindIndex(x => x.Id == r.Id);
        if (i >= 0) settings.Reminders[i] = r;
        else
        {
            if (settings.Reminders.Count >= 50) throw new ShellException("Ko'pi bilan 50 ta eslatma.");
            settings.Reminders.Add(r);
        }
        settings.Save();
        return RemindersState();
    }

    public RemindersDto RemoveReminder(string id)
    {
        settings.Reminders.RemoveAll(x => x.Id == id);
        settings.Save();
        return RemindersState();
    }

    /// <summary>Kuniga bir marta (soat 9:00 dan keyin): muddati yaqin eslatmalar Telegramga.</summary>
    async Task RemindIfDueAsync()
    {
        var now = DateTime.Now;
        var today = now.ToString("yyyy-MM-dd");
        if (now.Hour < 9 || settings.LastReminderNotice == today || settings.Reminders.Count == 0 || settings.TelegramChatId.Length == 0) return;
        var due = IshonchCore.Planner.ReminderPlanner.DueForNotice(settings.Reminders, DateOnly.FromDateTime(now));
        settings.LastReminderNotice = today;
        settings.Save();
        if (due.Count == 0) return;
        try
        {
            using var tg = Telegram();
            await tg.SendTextAsync(ChatId(), IshonchCore.Planner.ReminderPlanner.NoticeText(due), CancellationToken.None);
            journal.Append("telegram", "", $"Muddat eslatmasi: {due.Count} ta", "done", string.Join("; ", due.Select(d => d.Reminder.Title)));
        }
        catch (Exception e) { Log.Error("Eslatma", e); }
    }

    IshonchCore.Planner.CbuRates? rates;

    public Task<IReadOnlyList<IshonchCore.Planner.CurrencyRate>> RatesAsync(CancellationToken ct) =>
        (rates ??= new IshonchCore.Planner.CbuRates(new HttpClient())).GetAsync(ct);

    // ---- MCP (Claude Desktop va boshqa AI ilovalari) ----

    IshonchCore.Ai.McpServer? mcp;
    readonly CancellationTokenSource mcpStop = new();
    bool mcpRunning;

    void StartMcp()
    {
        mcp = new IshonchCore.Ai.McpServer(this, AppInfo.Text);
        mcpRunning = true;
        _ = Task.Run(async () =>
        {
            try { await McpPipe.ServeAsync((line, ct) => OnUi(() => mcp.HandleAsync(line, ct)), mcpStop.Token); }
            catch (Exception e) { Log.Error("MCP server", e); }
            finally { mcpRunning = false; }
        });
    }

    IReadOnlyList<IshonchCore.Ai.McpBase> IshonchCore.Ai.IMcpHost.Bases() =>
        ReadyBases().Select(b => new IshonchCore.Ai.McpBase(b.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), b.Firm, b.Db)).ToList();

    async Task<IAssistantTools> IshonchCore.Ai.IMcpHost.ToolsForAsync(IshonchCore.Ai.McpBase? mb, CancellationToken ct)
    {
        var kb = await KnowledgeAsync(ct);
        if (mb is null) return new OneCAssistantTools(null, kb);
        var b = FindBase(int.Parse(mb.Id, System.Globalization.CultureInfo.InvariantCulture)) ?? throw new ShellException("Baza topilmadi.");
        var conn = Connect(b);
        return new OneCAssistantTools(conn.Client, kb, conn.Reports);
    }

    void IshonchCore.Ai.IMcpHost.Called(IshonchCore.Ai.McpBase? b, string tool, bool ok)
    {
        Log.Write($"MCP: {tool} {(b is null ? "" : b.Db)} {(ok ? "ok" : "xato")}");
        journal.Append("mcp", b is null ? "" : $"{b.Firm} ({b.Db})", "AI ilovasi (MCP): " + tool, ok ? "done" : "failed");
    }

    public async Task<SavedFileDto> SaveDebtLettersAsync(BaseEntry b, DateOnly date, string kind, decimal minAmount, CancellationToken ct)
    {
        var r = Reports(b);
        var plan = await r.PlanAsync(ct);
        var parties = DebtLetters.Select(await r.Data.PartyBalancesAsync(date, plan.Debts, ct), kind, minAmount);
        var content = DebtLetters.Docx(b.Firm, b.Inn, date, kind, parties);
        var name = $"{(kind == "reminder" ? "Qarz eslatmalari" : "Qoldiqni tasdiqlash")} {date:yyyy-MM-dd} ({parties.Count} ta).docx";
        var path = SaveFile(Path.Combine("Qarz xatlari", ActDocument.SafeFileName(b.Firm)), name, content);
        journal.Append("act", BaseName(b), $"Qarz xatlari: {parties.Count} ta ({(kind == "reminder" ? "eslatma" : "tasdiqlash")})", "done", path);
        return new SavedFileDto(path, Path.GetFileName(path), false);
    }

    public McpInfoDto GetMcpInfo()
    {
        var path = McpPipe.ClaudeConfigPath;
        var connected = false;
        try { connected = File.Exists(path) && File.ReadAllText(path).Contains("\"ishonch\"", StringComparison.Ordinal); } catch (IOException) { }
        return new McpInfoDto(mcpRunning, Directory.Exists(Path.GetDirectoryName(path)), connected, McpPipe.ManualConfig, ReadyBases().Count);
    }

    public string ConnectClaudeDesktop()
    {
        var m = McpPipe.ConnectClaudeDesktop();
        journal.Append("settings", "", "Claude Desktop ga MCP ulandi", "done", McpPipe.ClaudeConfigPath);
        return m;
    }

    public void SetAllowWrite(bool allow)
    {
        if (settings.AllowWrite == allow) return;
        settings.AllowWrite = allow;
        settings.Save();
        journal.Append("settings", "", allow ? "1C ga yozishga ruxsat YOQILDI" : "1C ga yozishga ruxsat o'chirildi", "done");
        Log.Write("1C ga yozishga ruxsat: " + allow);
    }
}
