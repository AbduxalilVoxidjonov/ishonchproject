using System.Diagnostics;
using System.Reflection;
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
using IshonchDesktop.UI;
using IshonchDesktop.Update;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace IshonchDesktop.Shell;

/// <summary>
/// Bosh sahifa — yangi interfeys (shell-ui, React). Exe ichiga joylangan sahifa WebView2 da ochiladi va
/// <see cref="ShellProtocol"/> orqali gaplashadi. Tashqi tomonga eski HomeControl dagi hodisalarni chiqaradi,
/// shuning uchun MainForm dagi tab/panel ochish mantiqi o'zgarmaydi.
/// </summary>
public sealed class ShellHost : UserControl, IUpdateView
{
    /// <summary>Sahifa manzili: haqiqiy internetda yo'q nom, so'rovlar exe ichidagi fayllardan javob oladi.</summary>
    public const string Origin = "https://ishonch.shell/";
    const string ResourcePrefix = "shell/";

    readonly BaseStore store;
    readonly Settings settings;
    readonly WinShell service;
    readonly WebView2 view = new() { Dock = DockStyle.Fill };
    CoreWebView2? core;
    double zoom = 1.0;

    public event Action<BaseEntry>? OpenOneC;
    /// <summary>Bazaning 1C veb-oynasi tabi (ochiq bo'lmasa fonda ochiladi) — «1C oynasi orqali» hisobotlar uchun.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<BaseEntry, WebTab>? OneCTab { get; set; }

    /// <summary>Bazaning saqlangan 1C logini (1C veb-oynasiga avtomatik kirish uchun).</summary>
    public (string User, string Password)? SavedLogin(BaseEntry b) => service.SavedLogin(b);
    public event Action<BaseEntry?>? OpenSoliq;
    public event Action<BaseEntry>? OpenMarking;
    public event Action<BaseEntry>? OpenUnmarked;
    /// <summary>COM orqali markirovkasiz sotish (1C oynasisiz, alohida tab).</summary>
    public event Action<BaseEntry>? OpenUnmarkedCom;
    /// <summary>COM orqali markirovkali sotish (1C oynasisiz, alohida tab).</summary>
    public event Action<BaseEntry>? OpenMarkedCom;
    public event Action<BaseEntry>? Open4790;
    public event Action? OpenBatchDebtor;
    public event Action<BaseEntry>? OpenDebtor;
    public event Action<BaseEntry>? OpenMaterial;
    public event Action<BaseEntry>? OpenDoverennost;
    public event Action<BaseEntry?>? OpenMarkCheck;
    public event Action? OpenElektr;
    public event Action? OpenCrm;
    public event Action? OpenDidox;
    public event Action? OpenCheklar;
    public event Action? OpenSoliqCabinet;
    public event Action? OpenIjara;
    /// <summary>Yordam bo'limidagi amal (<see cref="ShellProtocol.HelpActions"/>).</summary>
    public event Action<string>? HelpAction;
    public event Action? CheckUpdatesClicked;
    public event Action? InstallUpdateClicked;
    public event Action<string>? UpdateTokenEntered;
    /// <summary>Tanlangan baza o'zgardi; null — tanlov bekor qilindi.</summary>
    public event Action<BaseEntry?>? SelectionChanged;
    public event Action<double>? ZoomChanged;

    public ShellHost(BaseStore store, Settings settings)
    {
        this.store = store;
        this.settings = settings;
        service = new WinShell(this, store, settings);
        Dock = DockStyle.Fill;
        // Sahifa yuklanguncha oq chaqnamasin: interfeysning fon rangi
        view.DefaultBackgroundColor = Color.FromArgb(248, 250, 252);
        Controls.Add(view);
        HandleCreated += async (_, _) => await InitAsync();
        HandleCreated += (_, _) => service.Start();
        // Markirovka panellari yangi kod qo'shsa — sahifa ro'yxatni yangilaydi (istalgan oqimdan keladi)
        Marking.UnsellableStore.Changed += OnUnsellableChanged;
        Epos.EposJournal.Changed += OnEposChanged;
        Disposed += (_, _) =>
        {
            Marking.UnsellableStore.Changed -= OnUnsellableChanged;
            Epos.EposJournal.Changed -= OnEposChanged;
            // 1C ulanishlari (COM worker jarayonlari), taymer va MCP dastur bilan birga yopiladi
            service.Dispose();
        };
        // Oldingi ishga tushirishdan qolib ketgan worker lar (dastur yiqilgan bo'lsa) va eski versiya papkalari
        _ = Task.Run(() =>
        {
            try { ComPlatform.CleanupWorkers(); }
            catch (Exception e) { Log.Error("COM worker tozalash", e); }
        });
    }

    public double Zoom => zoom;

    // ---- WebView2 ------------------------------------------------------------------------------

    async Task InitAsync()
    {
        try
        {
            await view.EnsureCoreWebView2Async(await WebTab.GetEnvironmentAsync("shell"));
        }
        catch (Exception e)
        {
            Log.Error("Shell WebView2", e);
            ShowFallback("Interfeysni ochib bo'lmadi: Microsoft Edge WebView2 Runtime o'rnatilganini tekshiring.\n\n" + e.Message);
            return;
        }

        core = view.CoreWebView2;
        var s = core.Settings;
        s.AreDevToolsEnabled = Environment.GetEnvironmentVariable("ISHONCH_DEBUG_PORT") is { Length: > 0 };
        s.AreDefaultContextMenusEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsZoomControlEnabled = true;
        // Brauzerning o'z tugmalari (Ctrl+P — chop etish, Ctrl+F, F5…) o'chiq: Ctrl+P — bazani qadash.
        // Oyna tugmalari (Ctrl+W, Ctrl+Tab, Ctrl+T) baribir MainForm.ProcessCmdKey ga yetib boradi.
        s.AreBrowserAcceleratorKeysEnabled = false;

        view.ZoomFactor = zoom;
        view.ZoomFactorChanged += (_, _) =>
        {
            zoom = view.ZoomFactor;
            ZoomChanged?.Invoke(zoom);
        };

        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnResource;
        core.WebMessageReceived += OnMessage;
        // Sahifa faqat o'z manzilida qoladi; tashqi havolalar oddiy brauzerda ochiladi
        core.NavigationStarting += (_, e) =>
        {
            if (e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) return;
            e.Cancel = true;
            OpenExternal(e.Uri);
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            OpenExternal(e.Uri);
        };
        core.ProcessFailed += (_, e) => Log.Write("Shell WebView2 jarayoni to'xtadi: " + e.ProcessFailedKind);
        core.Navigate(Origin + "index.html");
    }

    void OnResource(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (core is null) return;
        var path = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
        if (path.Length == 0) path = "index.html";
        var bytes = Resource(path);
        e.Response = bytes is null
            ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
            : core.Environment.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK",
                $"Content-Type: {ContentType(path)}\r\nCache-Control: no-store");
    }

    static byte[]? Resource(string path)
    {
        if (path.Contains("..")) return null;
        var asm = Assembly.GetExecutingAssembly();
        // Windows da MSBuild papka ajratgichini "\" yozadi: ikkalasi ham sinab ko'riladi
        using var s = asm.GetManifestResourceStream(ResourcePrefix + path)
            ?? asm.GetManifestResourceStream(ResourcePrefix + path.Replace('/', '\\'));
        if (s is null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".ico" => "image/x-icon",
        ".woff2" => "font/woff2",
        ".json" => "application/json",
        _ => "application/octet-stream",
    };

    async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Faqat o'zimizning sahifadan
        if (core is null || !e.Source.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var reply = await ShellProtocol.HandleAsync(e.WebMessageAsJson, service, ex => Log.Error("Shell buyrug'i", ex));
            if (reply is not null && core is not null && !IsDisposed) core.PostWebMessageAsJson(reply);
        }
        catch (Exception ex)
        {
            Log.Error("Shell javobi", ex);
        }
    }

    void Post(string name, object? data)
    {
        try { core?.PostWebMessageAsJson(ShellProtocol.Event(name, data)); }
        catch (Exception e) { Log.Error("Shell hodisasi " + name, e); }
    }

    void ShowFallback(string text)
    {
        Controls.Clear();
        Controls.Add(new Label
        {
            Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Segoe UI", 11f), Padding = new Padding(40),
        });
    }

    static void OpenExternal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception e) { Log.Error("Tashqi havola", e); }
    }

    // ---- MainForm uchun (eski HomeControl bilan bir xil) ----------------------------------------

    void OnUnsellableChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => Post("unsellable.changed", null)); } catch { /* yopilmoqda */ }
    }

    void OnEposChanged()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => Post("epos.changed", null)); } catch { /* yopilmoqda */ }
    }

    /// <summary>Interfeysda bo'limni ochadi (masalan eski saqlangan «unsellable» tabi o'rniga).</summary>
    public void ShowSection(string section) => Post("navigate", new { section });

    public void Select(int id)
    {
        if (store.Bases.All(b => b.Id != id)) return;
        service.SetSelected(id);
        Post("base.selected", new { id });
    }

    /// <summary>Bosh sahifa masshtabi (0.7–2.0).</summary>
    public void SetZoom(double z)
    {
        z = Math.Round(Math.Clamp(z, 0.7, 2.0), 2);
        if (Math.Abs(z - zoom) < 0.001) return;
        ApplyZoom(z);
        ZoomChanged?.Invoke(zoom);
    }

    public void ApplyZoom(double z)
    {
        zoom = Math.Clamp(z, 0.7, 2.0);
        if (core is not null) view.ZoomFactor = zoom;
    }

    // ---- IUpdateView ---------------------------------------------------------------------------

    public void ShowUpdateBanner(string? text)
    {
        service.Update = service.Update with { Banner = text };
        Post("update.status", service.Update);
    }

    public void RefreshUpdateStatus() => Post("update.status", service.Update);

    public void SetCheckingUpdates(bool busy)
    {
        service.Update = service.Update with { Checking = busy };
        Post("update.status", service.Update);
    }

    // ---- Windows platformasi uchun ShellService --------------------------------------------------

    /// <summary>ShellService ning Windows qismi: WebView2 ga hodisalar, UI oqimi, DPAPI, COM worker, Explorer, MainForm panellari.</summary>
    sealed class WinShell(ShellHost host, BaseStore store, Settings settings) : ShellService(store, settings)
    {
        public void SetSelected(int id) => selectedId = id;

        protected override void Post(string name, object? data) => host.Post(name, data);

        readonly Dictionary<string, OneCWebReports> webReports = new();

        protected override bool FullUi => AppInfo.FullUi;

        protected override IOneCWebReports? WebReports(BaseEntry b) =>
            host.OneCTab is not { } open ? null
                : webReports.TryGetValue(b.ProfileKey, out var w) ? w
                : webReports[b.ProfileKey] = new OneCWebReports(host, () => open(b));

        protected override Task<T> OnUi<T>(Func<Task<T>> f)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                host.BeginInvoke(async () =>
                {
                    try { tcs.SetResult(await f()); }
                    catch (Exception e) { tcs.SetException(e); }
                });
            }
            catch (InvalidOperationException e) { tcs.SetException(e); } // oyna yopilgan
            return tcs.Task;
        }

        protected override void RunOnUi(Action a)
        {
            if (host.IsDisposed || !host.IsHandleCreated) return;
            if (host.InvokeRequired) host.BeginInvoke(a); else a();
        }

        protected override void Reveal(string path) =>
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose();

        /// <summary>Bank qoidalari — Bloknotda (saqlangach keyingi tekshiruvda o'qiladi).</summary>
        public override void OpenBankRules() =>
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{BankRulesPath()}\"") { UseShellExecute = true })?.Dispose();

        protected override string Protect(string plain, byte[] entropy) =>
            Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), entropy, DataProtectionScope.CurrentUser));

        protected override string? Unprotect(string? enc, byte[] entropy)
        {
            if (enc is not { Length: > 0 }) return null;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(enc), entropy, DataProtectionScope.CurrentUser)); }
            catch (Exception e) when (e is CryptographicException or FormatException) { return null; }
        }

        public override IReadOnlyList<EposReceiptDto> ListEposReceipts()
        {
            // Eski yozuvlarda faqat baza nomi bor — firma va STIR bazalar ro'yxatidan to'ldiriladi
            var byDb = store.Bases.GroupBy(b => b.Db, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            string Firm(Epos.EposReceipt r) => r.Firm.Length > 0 ? r.Firm : byDb.TryGetValue(r.Db, out var b) ? b.Firm : "";
            string Inn(Epos.EposReceipt r) => r.Inn.Length > 0 ? r.Inn : byDb.TryGetValue(r.Db, out var b) ? b.Inn : "";
            // Fiskal modul: chekda yozilgani, bo'lmasa shu bazaga biriktirilgan modul
            string Module(Epos.EposReceipt r) => r.Module.Length > 0 ? r.Module
                : r.TerminalId.Length > 0 ? r.TerminalId
                : byDb.TryGetValue(r.Db, out var b) && ZoomStore.Settings?.EposByBase.TryGetValue(b.ProfileKey, out var e) == true ? e!.Module : "";
            return Epos.EposJournal.All().Select(r => new EposReceiptDto(r.Id, r.Kind, r.Time.ToString("yyyy-MM-dd HH:mm:ss"), Firm(r), Inn(r), r.Db, Module(r),
                r.TerminalId, r.ReceiptSeq, r.FiscalSign, r.DateTime, r.QrUrl, r.TotalTiyin / 100m, r.CashTiyin / 100m, r.CardTiyin / 100m,
                r.Items.Select(i => new EposItemDto(i.Name, i.ClassCode, i.Amount / 1000m, i.PriceTiyin / 100m, i.VatPercent, i.VatTiyin / 100m, i.Label ?? "")).ToList(),
                r.RefundOf, r.RefundedBy, r.Legacy, r.Source, r.ExternalId)).ToList();
        }

        public override async Task<string> ImportEposAsync(CancellationToken ct)
        {
            var r = await Epos.EposImport.RunAsync(store.Bases.ToList(), t => RunOnUi(() => Post("epos.progress", new { text = t })), ct);
            if (r.Communicators == 0)
                throw new ShellException("E-POS Communicator ga ulanib bo'lmadi" + (r.Errors.Count > 0 ? ": " + r.Errors[0] : " — u ishlab turganini tekshiring."));
            var text = $"Communicator: {r.Seen} ta chek ko'rildi, {r.Added} ta yangi qo'shildi" + (r.Updated > 0 ? $", {r.Updated} ta to'ldirildi" : "") + ".";
            return r.Errors.Count > 0 ? text + $" {r.Errors.Count} ta chekni o'qib bo'lmadi: {r.Errors[0]}" : text;
        }

        public override Task<string> RefundEposAsync(string id, CancellationToken ct) =>
            OnUi(async () =>
            {
                try { return await Epos.EposRefund.RunAsync(host.FindForm(), id); }
                catch (InvalidOperationException e) { throw new ShellException(e.Message); }
            });

        protected override bool ComSupported => true;

        protected override string ComStatus() => ComPlatform.Status();

        protected override IOneCQueryRunner CreateComQueries(BaseEntry b, OneCPrefs? p, string server, string db, string user, string password, out ComWorkerRunner? runner)
        {
            var candidates = ComPlatform.Candidates(Remembered(p));
            if (candidates.Count == 0)
            {
                runner = null;
                return new ComUnavailableRunner(ComPlatform.Status());
            }
            // Bir baza — bitta umumiy COM ulanish (markirovka oynalari bilan bir xil): har bo'lim alohida ulanmaydi
            if (p is { User.Length: > 0, PasswordProtected.Length: > 0 })
            {
                try
                {
                    runner = Unmarked.UnmarkedComRunner.Shared(b, settings);
                    return runner;
                }
                catch (Exception e) { Log.Write($"Umumiy COM ulanish olinmadi ({e.Message}) — alohida ulanadi"); }
            }
            runner = new ComWorkerRunner(candidates, c =>
                {
                    MakeRoomForCom(b.ProfileKey);
                    return new ProcessStartInfo(ComPlatform.WorkerPath(c.Is64));
                },
                ComWorkerRunner.ConnectionString(server, db, user, password), onConnected: c => Remember(b, c),
                freeLicenses: () => FreeIdleCom(except: b.ProfileKey));
            return runner;
        }

        // ---- ERI kalitlar paroli (Sozlamalar → Kalitlar paroli): bir marta kiritiladi, DPAPI bilan shifrlanadi, hamma bo'limda o'zi kiritiladi ----

        public override async Task<KeyPasswordsDto> ListKeyPasswordsAsync(CancellationToken ct)
        {
            try
            {
                var certs = await IshonchDesktop.Crm.EImzoClient.ListAsync(true);
                var now = DateTime.Now;
                var saved = IshonchDesktop.Cheklar.KabinetAuto.Get().Firms.Where(f => f.Pw.Length > 0).Select(f => f.Serial).ToHashSet();
                var tinSaved = IshonchDesktop.Cheklar.KabinetAuto.Get().TinPw.Keys.ToHashSet();
                var seen = new Dictionary<string, int>();
                var list = certs.Where(c => c.Serial.Length > 0).Select(c =>
                {
                    var t = IshonchDesktop.Cheklar.SoliqCabinetHost.KeyTitle(c);
                    seen[t] = seen.GetValueOrDefault(t) + 1;
                    return new KeyPasswordDto(c.Serial, seen[t] == 1 ? t : $"{t} ({seen[t]})", c.Name, c.IsExpired(now), saved.Contains(c.Serial) || (c.OrgTin.Length > 0 && tinSaved.Contains(c.OrgTin)), !IshonchDesktop.Cheklar.KabinetAuto.IsHidden(c.Serial));
                }).OrderBy(k => k.Expired).ThenBy(k => k.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
                return new KeyPasswordsDto(list, "");
            }
            catch (Exception e) when (e is IshonchDesktop.Crm.EImzoException or HttpRequestException or TaskCanceledException)
            {
                return new KeyPasswordsDto([], "E-IMZO ishlamayapti yoki kalit topilmadi: " + e.Message);
            }
        }

        public override void SaveKeyPassword(string serial, string password)
        {
            var cert = IshonchDesktop.Crm.EImzoClient.ListAsync(true).GetAwaiter().GetResult().FirstOrDefault(c => c.Serial == serial)
                ?? throw new ShellException("Kalit topilmadi — E-IMZO ishlab turganini tekshiring.");
            var firms = IshonchDesktop.Cheklar.KabinetAuto.Get().Firms;
            var on = firms.FirstOrDefault(f => f.Serial == serial)?.On ?? true;
            IshonchDesktop.Cheklar.KabinetAuto.SetFirm(cert, IshonchDesktop.Cheklar.SoliqCabinetHost.KeyTitle(cert), on, password);
        }

        public override void SetKeyActive(string serial, bool active) => IshonchDesktop.Cheklar.KabinetAuto.SetActive(serial, active);

        public override void RemoveKeyPassword(string serial)
        {
            // parol o'chadi; avto-yangilash ro'yxatidagi firma qoladi (parolsiz)
            var f = IshonchDesktop.Cheklar.KabinetAuto.Get().Firms.FirstOrDefault(x => x.Serial == serial);
            if (f is null) return;
            var cert = IshonchDesktop.Crm.EImzoClient.ListAsync(true).GetAwaiter().GetResult().FirstOrDefault(c => c.Serial == serial);
            if (cert is not null) IshonchDesktop.Cheklar.KabinetAuto.SetFirm(cert, f.Title, f.On, "");
            else IshonchDesktop.Cheklar.KabinetAuto.RemoveFirm(serial);
        }

        public override async Task<OneCTestDto> RegisterComAsync(CancellationToken ct)
        {
            var message = await ComPlatform.RegisterAsync();
            // Yangi ro'yxat — eski (COM siz) ulanishlar qayta yaratilsin
            DropAllClients();
            return new OneCTestDto(ComPlatform.Installs().Count > 0, message, 0);
        }

        public override void SelectBase(BaseEntry b)
        {
            base.SelectBase(b);
            host.SelectionChanged?.Invoke(b);
        }

        public override void ClearSelection()
        {
            base.ClearSelection();
            host.SelectionChanged?.Invoke(null);
        }

        public override void OpenForBase(BaseEntry b, string action)
        {
            selectedId = b.Id;
            switch (action)
            {
                case "oneC": host.OpenOneC?.Invoke(b); break;
                case "soliq": host.OpenSoliq?.Invoke(b); break;
                case "marking": host.OpenMarking?.Invoke(b); break;
                case "unmarked": host.OpenUnmarked?.Invoke(b); break;
                case "doverennost": host.OpenDoverennost?.Invoke(b); break;
                case "debtor": host.OpenDebtor?.Invoke(b); break;
                case "material": host.OpenMaterial?.Invoke(b); break;
                case "u4790": host.Open4790?.Invoke(b); break;
                case "markCheck": host.OpenMarkCheck?.Invoke(b); break;
            }
        }

        public override void OpenApp(string target)
        {
            switch (target)
            {
                case "soliq": host.OpenSoliq?.Invoke(null); break;
                case "markCheck": host.OpenMarkCheck?.Invoke(null); break;
                case "batchDebtor": host.OpenBatchDebtor?.Invoke(); break;
                case "elektr": host.OpenElektr?.Invoke(); break;
                case "crm": host.OpenCrm?.Invoke(); break;
                case "didox": host.OpenDidox?.Invoke(); break;
                case "cheklar": host.OpenCheklar?.Invoke(); break;
                case "soliqCabinet": host.OpenSoliqCabinet?.Invoke(); break;
                case "ijara": host.OpenIjara?.Invoke(); break;
                case "unmarkedCom":
                case "markedCom":
                    PickComBase(target == "markedCom");
                    break;
            }
        }

        /// <summary>COM bo'limi: 1C ulanishi saqlangan bazalar ro'yxatidan tanlanadi (hozir tanlangani belgilangan).</summary>
        void PickComBase(bool marked)
        {
            var connected = store.Bases.Where(x => Unmarked.UnmarkedComRunner.Supported(x, settings)).OrderBy(x => x.Firm).ToList();
            if (connected.Count == 0)
                throw new ShellException("1C ulanishi saqlangan baza yo'q — avval bazani tanlab, Sozlamalar → «1C ulanish» da login va parolni saqlang.");
            var current = store.Bases.FirstOrDefault(x => x.Id == selectedId);
            // WebView xabari ichida modal oyna ochilmasin — keyingi siklda
            host.BeginInvoke(() =>
            {
                var b = UI.ComBasePicker.Pick(host.FindForm(), marked ? "COM orqali markirovkali" : "COM orqali markirovkasiz", connected, current);
                if (b is null) return;
                selectedId = b.Id;
                if (marked) host.OpenMarkedCom?.Invoke(b); else host.OpenUnmarkedCom?.Invoke(b);
            });
        }

        public override void OpenBasesFile() =>
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Paths.BasesFile}\"") { UseShellExecute = true });

        public override void CheckUpdates() => host.CheckUpdatesClicked?.Invoke();
        public override void InstallUpdate() => host.InstallUpdateClicked?.Invoke();
        public override void SetUpdateToken(string token) => host.UpdateTokenEntered?.Invoke(token);
        public override void Help(string action) => host.HelpAction?.Invoke(action);
        public override void Copy(string text) => Clipboard.SetText(text);
    }
}
